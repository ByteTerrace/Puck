using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Puck.Text;
using Puck.SdfVm.Views;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>Local creation geometry shared by rigid bodies and admitted static placements. Copies own a root pose and identity, never field instructions.</summary>
public sealed partial class WorldRigidAssets {
    private sealed record AssetMetadata(bool Rigid, float Reach, int Slots);

    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPrototype, AssetMetadata> MetadataCache = new();

    private readonly List<WorldPrototype> m_assets = [];
    private readonly Dictionary<string, int> m_indices = new(comparer: StringComparer.Ordinal);
    private readonly List<int> m_slots = [];
    // Each asset's seat, index for index with m_assets: its first row in the table, and its slot count.
    private readonly List<int> m_offsets = [];
    private readonly List<int> m_assetSlots = [];
    private readonly List<int> m_materials = [];
    private readonly List<float> m_reaches = [];
    // The largest scale any live body of each asset draws at, zero for an asset no body draws (PackTemplates writes it
    // into the asset's template rows).
    private readonly List<float> m_drawnScales = [];
    // The templates' palettes and retained emissions, in the one cache the static stamper keeps its rows' in
    // (WorldStaticPalettes): a rigid template's held by its creation, a static template's by its asset. Templates borrow
    // the builder only during emission; retained instructions and profiles are immutable. A template's emission is
    // retained with its own palette, so it replays wherever that palette is registered: a template or palette before it
    // coming or going (one avatar joining) re-emits no other template.
    private readonly WorldStaticPalettes m_retained = new();
    // The palette kinds the catalogue keeps of a creation (WorldStaticPalettes.Ids): a rigid template's, posed at its
    // root slot, and a static template's.
    private const int RigidPalette = -2;
    private const int StaticPalette = -3;
    // Each template's pick target, derived from its creation alone.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPrototype, WorldPickTarget> TemplateTargets = new();

    private static WorldPickTarget TemplateTarget(WorldPrototype creation) =>
        TemplateTargets.GetValue(key: creation, derive: static creation => new WorldPickTarget(BodyIndex: null, Placement: null) { Prototype = creation.Id });

    // The catalogue's template slots (SdfSlotSeats): each asset keeps a seat, by creation id, from the reconcile that
    // first uses it to the one that drops it or changes its slot count, so an asset coming or going moves no other
    // owner's rows. Every row a seat given back held reads parked from the first pack after (SdfSlotSeats.ParkUnheld).
    private readonly SdfSlotSeats m_slotSeats;
    private readonly Dictionary<string, (int Start, int Count)> m_assetSeats = new(comparer: StringComparer.Ordinal);
    private readonly List<string> m_seatsGone = [];
    // The tag the templates' seats carry (SdfSlotSeats.Take).
    internal const string TemplateTag = "rigid";

    /// <summary>Initializes a new instance of the <see cref="WorldRigidAssets"/> class.</summary>
    /// <param name="seats">The seat space the templates take their slots from: the one every other owner of the table the
    /// catalogue packs into takes its rows from, or <see langword="null"/> for a space of the catalogue's own.</param>
    public WorldRigidAssets(SdfSlotSeats? seats = null) {
        m_slotSeats = (seats ?? new SdfSlotSeats());
        m_scatterTemplate = ResolveScatterTemplate;
    }

    /// <summary>Gives back every template's seat, for a catalogue its owner lets go of while the seat space stands; the
    /// next reconcile seats its templates again.</summary>
    public void ReleaseSeats() {
        foreach (var (_, seat) in m_assetSeats) { m_slotSeats.Give(start: seat.Start); }
        m_assetSeats.Clear();
    }

    private readonly List<SdfVolume> m_volumes = [];
    private readonly List<object?> m_volumeOwners = [];
    private readonly List<(int Copy, SdfVolume Volume)> m_rootVolumes = [];
    private int[] m_rootVolumeSlots = [];
    private bool m_volumesDirty = true;

    private bool m_hasBodyVolumes;
    private long m_volumesRevision;
    private long m_poseRevision;

    private readonly List<SdfMeshInstance> m_copies = [];
    private readonly WorldScatterView m_scatter = new();
    private readonly Func<string, ScatterTemplate?> m_scatterTemplate;

    private int m_tailCount;
    // The scatter copies the tail's last seating laid, which the remnants and previews follow (SeatTail).
    private int m_seatedScatter;
    private long m_emittedTemplateVersion;

    private readonly Dictionary<int, WorldPickTarget> m_targets = [];
    private readonly List<WorldCreationInstances.BodyStamp> m_bodies = [];
    private readonly HashSet<int> m_liveBodies = [];
    private readonly Dictionary<int, RootMotion> m_motion = [];

    private WorldShapeIsolation? m_isolation;

    private sealed class RootMotion {
        public SecondOrderFollower3 Position;
        public SecondOrderFollower4 Orientation;
        public WorldEntityAddress Address;

        public int Epoch = -1;

        public int CarryEpoch;
        // The occupant the copy was last packed for and its stamp, which tell a new occupant of the body's population
        // slot from the one before (WorldRigidAssets.Transitions); null before the first pack.
        public WorldEntityAddress? Occupant;
        public WorldCreationInstances.BodyStamp? Occupied;

        public readonly WorldStateLease Reads = new();
    }

    /// <summary>Gets the template slots, in the composed program's address space.</summary>
    public IReadOnlyList<int> Slots => m_slots;
    /// <summary>Gets the instance ranges of the static templates the latest emission wrote, in the composed program's
    /// address space: every creation a static row shows or can show by a response, whether or not a copy draws it.</summary>
    public IReadOnlyList<SdfMeshTemplateRange> TemplateRanges => m_templateRanges;
    /// <summary>Gets the rigid copies at their current poses.</summary>
    public IReadOnlyList<SdfMeshInstance> Copies => m_copies;
    /// <summary>Gets whether every copy this catalog places is incidental to the world it is drawn in
    /// (<see cref="SdfMeshInstance.Incidental"/>): a catalog of a neighbour's rows projected across a seam. Default
    /// <see langword="false"/>, a catalog of the world's own rows, whose scatter copies alone are incidental.</summary>
    public bool Incidental { get; init; }
    /// <summary>Gets the seat space the templates take their slots from.</summary>
    public SdfSlotSeats Seats => m_slotSeats;
    /// <summary>Gets the template slots the catalogue's assets hold.</summary>
    public int SlotsUsed {
        get {
            var used = 0;

            foreach (var (_, seat) in m_assetSeats) { used += seat.Count; }
            return used;
        }
    }
    /// <summary>Gets a monotonic revision bumped whenever any rigid copy pose updates or reconciles.</summary>
    public long PoseRevision => m_poseRevision;
    /// <summary>Gets a monotonic revision bumped whenever <see cref="Volumes"/> changes.</summary>
    public long VolumesRevision {
        get {
            EnsureVolumes();

            return m_volumesRevision;
        }
    }
    /// <summary>Gets the live copies' bounded volumes in world space.</summary>
    public IReadOnlyList<SdfVolume> Volumes {
        get {
            EnsureVolumes();

            return m_volumes;
        }
    }
    /// <summary>Gets the copy identity each of <see cref="Volumes"/> stands for, index for index.</summary>
    public IReadOnlyList<object?> VolumeOwners {
        get {
            EnsureVolumes();

            return m_volumeOwners;
        }
    }

    private void EnsureVolumes() {
        var dirty = m_volumesDirty;

        if (!dirty && (m_rootVolumes.Count > 0)) {
            if (m_rootVolumeSlots.Length != m_rootVolumes.Count) {
                dirty = true;
            } else {
                for (var index = 0; (index < m_rootVolumes.Count); index++) {
                    if (m_copies[m_rootVolumes[index].Copy].FrameSlot != m_rootVolumeSlots[index]) {
                        dirty = true;
                        break;
                    }
                }
            }
        }

        if (!dirty) {
            return;
        }

        m_volumes.Clear();
        m_volumes.AddRange(collection: m_staticVolumes);
        m_volumeOwners.Clear();
        m_volumeOwners.AddRange(collection: m_staticVolumeOwners);
        if (m_rootVolumeSlots.Length != m_rootVolumes.Count) {
            m_rootVolumeSlots = ((m_rootVolumes.Count == 0) ? [] : new int[m_rootVolumes.Count]);
        }
        for (var index = 0; (index < m_rootVolumes.Count); index++) {
            var entry = m_rootVolumes[index];
            var slot = m_copies[entry.Copy].FrameSlot;

            m_rootVolumeSlots[index] = slot;
            m_volumes.Add(item: entry.Volume with { DynamicSlot = slot });
            m_volumeOwners.Add(item: m_copies[entry.Copy].Identity);
        }
        m_volumesDirty = false;
        m_volumesRevision++;
    }

    /// <summary>Returns whether geometry has no independently changing fields or parts: no shape of the rig a look plays
    /// has a writer (<see cref="CreationRig.HasPartMotion"/>), and nothing else changes its fields (a camera, a face,
    /// erosion or a morph).</summary>
    /// <param name="creation">The creation.</param>
    /// <param name="look">The look a body wears it with, whose part followers count as writers, or
    /// <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the creation is rigid; never for a composed creation
    /// (<see cref="WorldPrototype.ComposedFrom"/>) or one worn with a look's attachment choices.</returns>
    public static bool IsRigid(WorldPrototype creation, WorldLook? look = null) {
        // A composed creation is no row of the document, whose rows are the catalog's templates by id: the stamp pool
        // draws it as a form of its body, and draws its base there too, so a body changes between them as forms do.
        if ((creation.ComposedFrom is not null) || (look?.Attachments is { Count: > 0 })) { return false; }

        return (Metadata(creation: creation).Rigid && ((look is null) || !creation.Rig.Follow(partDynamics: look.Motion.PartDynamics).HasPartMotion));
    }

    // Definitions are immutable. Inspect their fields once, rather than once per wearing body per frame.
    private static AssetMetadata Metadata(WorldPrototype creation) => MetadataCache.GetValue(creation, static prototype => {
        var document = prototype.EngineDocument;
        var shapes = (document.Shapes ?? []);
        var rigid = (!prototype.Rig.HasPartMotion && (document.Cameras is not { Count: > 0 }) &&
            (document.Behavior?.Faces is not { Count: > 0 }) &&
            shapes.All(predicate: shape => ((shape.Erode is null) && (shape.Morph is null))));
        var mixed = (shapes.Any(predicate: shape => document.IsGlassShape(shape: shape)) && shapes.Any(predicate: shape => !document.IsGlassShape(shape: shape)));

        return new AssetMetadata(rigid, (rigid ? CreationStampEmitter.RenderReach(document, 1, null, composeBlends: true) : 0), (mixed ? 2 : 1));
    });

    /// <summary>Retains one template per eligible definition and copies every given body the catalogue copies, letting go
    /// of each body it copied that the list leaves out: <see cref="ReconcileAssets"/>, then
    /// <see cref="ReconcileBodies"/> over every body the catalogue holds or the list names.</summary>
    /// <param name="creations">The world's creations.</param>
    /// <param name="bodies">Every body stamp the scene draws.</param>
    /// <param name="looks">The world's looks, or <see langword="null"/> for none.</param>
    /// <param name="placements">The world's placements.</param>
    public void Reconcile(IReadOnlyList<WorldPrototype> creations, IReadOnlyList<WorldCreationInstances.BodyStamp> bodies, IReadOnlyList<WorldLook>? looks, IReadOnlyList<WorldPlacement> placements) {
        _ = ReconcileAssets(bodies: bodies, creations: creations, looks: looks, placements: placements);

        var changes = new List<WorldCreationInstances.BodyChange>(capacity: (bodies.Count + m_bodies.Count));
        var named = new HashSet<int>();

        foreach (var body in bodies) {
            if (named.Add(item: body.BodyIndex)) { changes.Add(item: new WorldCreationInstances.BodyChange(Body: body.BodyIndex, Stamp: body)); }
        }
        foreach (var held in m_bodies) {
            if (named.Add(item: held.BodyIndex)) { changes.Add(item: new WorldCreationInstances.BodyChange(Body: held.BodyIndex, Stamp: null)); }
        }
        ReconcileBodies(changes: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: changes));
    }

    /// <summary>Retains one template per creation the catalogue may copy for a body: every rigid creation a look, an
    /// inhabited placement or one of the given bodies names, whether or not a body wears it now, each on a seat it keeps
    /// while it stays, and lays the copies out again over the static copies the latest <see cref="ReconcileStatic"/>
    /// placed. Body membership is <see cref="ReconcileBodies"/>'s, which admits the template of a rigid creation a body
    /// brings later; call it after this for every body, since a body whose creation lost its template is no longer
    /// copied.</summary>
    /// <param name="creations">The world's creations.</param>
    /// <param name="looks">The world's looks, or <see langword="null"/> for none.</param>
    /// <param name="placements">The world's placements.</param>
    /// <param name="bodies">The bodies the scene draws, whose creations are held too, or <see langword="null"/> for
    /// none.</param>
    /// <returns>The creations visited.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="creations"/> or <paramref name="placements"/> is
    /// <see langword="null"/>.</exception>
    public int ReconcileAssets(IReadOnlyList<WorldPrototype> creations, IReadOnlyList<WorldLook>? looks, IReadOnlyList<WorldPlacement> placements, IReadOnlyList<WorldCreationInstances.BodyStamp>? bodies = null) {
        ArgumentNullException.ThrowIfNull(argument: creations);
        ArgumentNullException.ThrowIfNull(argument: placements);

        var used = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var body in (bodies ?? [])) { used.Add(item: body.Creation.Id); }
        foreach (var placement in placements) { if (placement.Inhabit is not null) { used.Add(item: placement.PrototypeId); } }
        foreach (var look in (looks ?? [])) {
            if (look.Source is WorldLookSource.Creation creation) { used.Add(item: creation.PrototypeId); }
        }
        m_assets.Clear();
        m_indices.Clear();
        m_offsets.Clear();
        m_assetSlots.Clear();
        m_reaches.Clear();
        m_drawnScales.Clear();
        foreach (var creation in creations) {
            if (!used.Contains(item: creation.Id) || !IsRigid(creation)) { continue; }
            ListAsset(creation: creation);
        }
        SeatAssets();
        m_templatesOwed = true;
        // Every copy reads its asset's seat, which this may have moved.
        m_wakeAll = true;
        LayCopies();
        return creations.Count;
    }

    // Lists a creation's template, by id, after the others.
    private void ListAsset(WorldPrototype creation) {
        var metadata = Metadata(creation: creation);

        m_indices.Add(key: creation.Id, value: m_assets.Count);
        m_assets.Add(item: creation);
        m_reaches.Add(item: metadata.Reach);
        m_drawnScales.Add(item: DrawnScale(asset: creation.Id));
        m_assetSlots.Add(item: metadata.Slots);
    }
    // Admits the template of a rigid creation a body brings that no template holds: listed after the others on a seat of
    // its own, so no other template's seat or order moves, and the next emission writes it.
    private void AdmitBodyAsset(WorldPrototype creation) {
        ListAsset(creation: creation);

        var asset = (m_assets.Count - 1);

        if (!m_assetSeats.TryGetValue(key: creation.Id.Value, value: out var seat)) {
            seat = (m_slotSeats.Take(count: m_assetSlots[asset], tag: TemplateTag), m_assetSlots[asset]);
            m_assetSeats.Add(key: creation.Id.Value, value: seat);
        }
        m_offsets.Add(item: seat.Start);
        m_templatesOwed = true;
    }

    /// <summary>Returns whether the catalogue copies a body wearing a stamp: its creation is rigid as its look plays it
    /// (<see cref="IsRigid"/>). A body it does not copy is the stamp pool's.</summary>
    /// <param name="stamp">The body's stamp.</param>
    /// <returns>Whether the body is a rigid copy here.</returns>
    public static bool TakesBody(WorldCreationInstances.BodyStamp stamp) => IsRigid(creation: stamp.Creation, look: stamp.Look);

    /// <summary>Brings the named bodies' copies to their stamps and touches no other body's: a body whose stamp the
    /// catalogue takes (<see cref="TakesBody"/>) keeps or gains a copy, and any other, a stamp of <see langword="null"/>
    /// included, lets its copy go, leaving a remnant that plays its look's leave effect. A body that leaves moves the last
    /// body's copy into its place, and a body that comes takes the place after the last, so no other copy moves; the next
    /// <see cref="Pack"/> reads the copies that moved or came.</summary>
    /// <param name="changes">The bodies, each once, with the stamp each draws now.</param>
    /// <returns>The bodies visited.</returns>
    public int ReconcileBodies(ReadOnlySpan<WorldCreationInstances.BodyChange> changes) {
        var moved = false;

        foreach (var (body, stamp) in changes) {
            var takes = ((stamp is { } drawn) && TakesBody(stamp: drawn));
            var held = m_bodyAt.TryGetValue(key: body, value: out var at);

            if (takes && !m_indices.ContainsKey(key: stamp!.Value.Creation.Id)) { AdmitBodyAsset(creation: stamp.Value.Creation); }

            if (held && takes) {
                ReplaceBody(at: at, stamp: stamp!.Value);
            } else if (held) {
                RemoveBody(at: at, leaves: (stamp is null));
            } else if (takes) {
                AddBody(stamp: stamp!.Value);
            } else {
                continue;
            }
            moved = true;
        }
        if (moved) {
            m_poseRevision++;
            CopiesChanged();
        }
        return changes.Length;
    }
    // A body's copy takes the stamp the body draws now, at its place.
    private void ReplaceBody(int at, WorldCreationInstances.BodyStamp stamp) {
        var before = m_bodies[at];

        NoteScale(stamp: before, add: false);
        NoteVolumes(stamp: before, add: false);
        m_bodies[at] = stamp;
        NoteScale(stamp: stamp, add: true);
        NoteVolumes(stamp: stamp, add: true);
        _ = m_awake.Add(index: at);
    }
    // A body's copy comes, after the last body's.
    private void AddBody(WorldCreationInstances.BodyStamp stamp) {
        var at = m_bodies.Count;

        m_bodies.Add(item: stamp);
        m_bodyAt[stamp.BodyIndex] = at;
        _ = m_liveBodies.Add(item: stamp.BodyIndex);
        m_copies.Insert(index: at, item: NewCopy());
        NoteScale(stamp: stamp, add: true);
        NoteVolumes(stamp: stamp, add: true);
        m_stateWatch.Forget(holder: at);
        _ = m_awake.Add(index: at);
    }
    // A body's copy goes, and a body that leaves the scene leaves a remnant that plays its look's leave effect from the
    // copy as it last stood; the last body's copy takes its place.
    private void RemoveBody(int at, bool leaves) {
        var stamp = m_bodies[at];
        var body = stamp.BodyIndex;
        var last = (m_bodies.Count - 1);

        _ = m_formPlays.RemoveAll(match: play => (play.Body == body));
        if (leaves && (stamp.Look.Transition?.Leave is { } leave) && (at < m_copies.Count)) {
            LeaveRemnant(body: body, creation: stamp.Creation, held: m_copies[at], leave: leave);
        }
        NoteScale(stamp: stamp, add: false);
        NoteVolumes(stamp: stamp, add: false);
        if (m_motion.Remove(key: body, value: out var motion)) { motion.Reads.Release(); }
        _ = m_targets.Remove(key: body);
        m_stateWatch.Forget(holder: at);
        m_stateWatch.Forget(holder: last);
        if (at != last) {
            m_bodies[at] = m_bodies[last];
            m_bodyAt[m_bodies[at].BodyIndex] = at;
            (m_copies[at], m_copies[last]) = (m_copies[last], m_copies[at]);
            _ = m_awake.Add(index: at);
            // A body with volumes holds them by its copy's place, which only a whole pack gathers again.
            m_wakeAll |= (m_bodies[at].Creation.EngineDocument.Volumes is { Count: > 0 });
        }
        m_bodies.RemoveAt(index: last);
        m_copies.RemoveAt(index: last);
        _ = m_bodyAt.Remove(key: body);
        _ = m_liveBodies.Remove(item: body);
    }
    // A copy no pack has written yet.
    private SdfMeshInstance NewCopy() => new(0, new object(), new DynamicTransform(Position: Vector3.Zero, Orientation: Quaternion.Identity), 1, IsDynamic: true) { Incidental = Incidental };
    // Lays the copies out as the bodies, then the static copies the latest ReconcileStatic placed, then the tail.
    private void LayCopies() {
        var copyCount = (m_bodies.Count + m_staticCopies.Count);

        // The tail (remnants + streamed procedural copies) comes off first so no body or static copy sits on a tail row.
        if (m_tailCount > 0) {
            var keep = Math.Max(val1: 0, val2: (m_copies.Count - m_tailCount));

            m_copies.RemoveRange(index: keep, count: (m_copies.Count - keep));
            m_tailCount = 0;
        }
        while ((m_copies.Count > 0) && m_remnants.Contains(item: m_copies[^1])) { m_copies.RemoveAt(index: (m_copies.Count - 1)); }
        while (m_copies.Count < copyCount) { m_copies.Add(item: NewCopy()); }
        if (m_copies.Count > copyCount) { m_copies.RemoveRange(copyCount, (m_copies.Count - copyCount)); }
        SeatTail();
    }

    // The finite scales the copied bodies of each creation draw at, by creation id, largest last, so the largest an
    // asset's template rows carry is read without visiting its bodies.
    private readonly Dictionary<string, SortedSet<(float Scale, int Body)>> m_scalesByAsset = new(comparer: StringComparer.Ordinal);
    // Whether a template's rows owe a write the next pack makes, since an asset's seat or largest drawn scale moved.
    private bool m_templatesOwed = true;
    // The rigid bodies whose creation authors volumes.
    private int m_bodiesWithVolumes;

    // The largest scale a copied body of a creation draws at, zero for none.
    private float DrawnScale(string asset) => ((m_scalesByAsset.TryGetValue(key: asset, value: out var scales) && (scales.Count > 0)) ? scales.Max.Scale : 0f);
    // Counts a body's scale in or out of its asset's, keeping the asset's template rows' scale.
    private void NoteScale(WorldCreationInstances.BodyStamp stamp, bool add) {
        if (!float.IsFinite(f: stamp.Scale)) { return; }

        var id = stamp.Creation.Id.Value;

        if (!m_scalesByAsset.TryGetValue(key: id, value: out var scales)) {
            if (!add) { return; }
            m_scalesByAsset.Add(key: id, value: scales = []);
        }
        _ = (add ? scales.Add(item: (stamp.Scale, stamp.BodyIndex)) : scales.Remove(item: (stamp.Scale, stamp.BodyIndex)));
        if (m_indices.TryGetValue(key: id, value: out var asset) && (m_drawnScales[asset] != DrawnScale(asset: id))) {
            m_drawnScales[asset] = DrawnScale(asset: id);
            m_templatesOwed = true;
        }
    }
    // Counts a body's volumes in or out: a copy with volumes coming, going or changing has the next pack gather every
    // copy's root volumes again.
    private void NoteVolumes(WorldCreationInstances.BodyStamp stamp, bool add) {
        if (stamp.Creation.EngineDocument.Volumes is not { Count: > 0 }) { return; }
        m_bodiesWithVolumes += (add ? 1 : -1);
        m_hasBodyVolumes = (m_bodiesWithVolumes > 0);
        m_volumesDirty = true;
        m_wakeAll = true;
    }

    // Seats the reconciled assets: an asset that left, or whose slot count changed, gives its seat up first, then every
    // asset without one takes the lowest free run that holds it, in catalogue order, and m_offsets takes each seat.
    private void SeatAssets() {
        m_seatsGone.Clear();
        foreach (var (id, seat) in m_assetSeats) {
            if (!m_indices.TryGetValue(key: id, value: out var asset) || (m_assetSlots[asset] != seat.Count)) { m_seatsGone.Add(item: id); }
        }
        foreach (var id in m_seatsGone) {
            m_slotSeats.Give(start: m_assetSeats[id].Start);
            _ = m_assetSeats.Remove(key: id);
        }
        for (var asset = 0; (asset < m_assets.Count); asset++) {
            var id = m_assets[asset].Id.Value;

            if (!m_assetSeats.TryGetValue(key: id, value: out var seat)) {
                seat = (m_slotSeats.Take(count: m_assetSlots[asset], tag: TemplateTag), m_assetSlots[asset]);
                m_assetSeats.Add(key: id, value: seat);
            }
            m_offsets.Add(item: seat.Start);
        }
    }

    /// <summary>Gets whether streamed scatter cells are still being generated or wait for a template
    /// (<see cref="WorldScatterView.HasPendingCells"/>).</summary>
    public bool HasPendingScatterCells => m_scatter.HasPendingCells;

    /// <summary>Advances streamed scatter (<see cref="WorldScatterView.Update"/>) and seats its copies when they changed.</summary>
    /// <param name="definition">The presentation definition.</param>
    /// <param name="mirror">The state mirror, or <see langword="null"/>.</param>
    /// <param name="jobs">The job pool cells are generated on, or <see langword="null"/>.</param>
    /// <param name="fallbackViewer">The position streamed around before any view is recorded, in metres.</param>
    public void UpdateScatter(WorldDefinition definition, WorldStateMirror? mirror, Puck.Hosting.Jobs.JobPool? jobs, Vector3 fallbackViewer) {
        if (m_scatter.Update(definition: definition, fallbackViewer: fallbackViewer, jobs: jobs, mirror: mirror, resolveTemplate: m_scatterTemplate,
            templateVersion: m_emittedTemplateVersion)) {
            SeatTail();
        }
    }
    /// <summary>Records the frame's view positions, which the next <see cref="UpdateScatter"/> streams around.</summary>
    /// <param name="viewers">The views' camera positions, in metres.</param>
    public void NoteScatterViewers(ReadOnlySpan<Vector3> viewers) => m_scatter.NoteViewers(viewers: viewers);
    // The templates the latest Emit wrote, in order, and each one's slot offset.
    private readonly List<WorldPrototype> m_emittedAssets = [];
    private readonly List<int> m_emittedOffsets = [];
    private long m_emissionSerial;

    /// <summary>Returns a serial that moves whenever <see cref="Emit"/> would write other templates than its latest call
    /// wrote: other creations, another order, other seats, or other static templates
    /// (<see cref="StaticTemplatesStand"/>). What an emission also reads from its caller (the isolation, the colours, the
    /// text) is the caller's to follow.</summary>
    /// <returns>The serial.</returns>
    public long TakeEmissionSerial() {
        var stands = (StaticTemplatesStand && (m_assets.Count == m_emittedAssets.Count));

        for (var index = 0; (stands && (index < m_assets.Count)); index++) {
            stands = (ReferenceEquals(objA: m_assets[index], objB: m_emittedAssets[index]) && (m_offsets[index] == m_emittedOffsets[index]));
        }
        if (!stands) { m_emissionSerial++; }
        return m_emissionSerial;
    }
    /// <summary>Emits each local template once. Body membership and styling do not affect this program.</summary>
    public void Emit(SdfProgramBuilder builder, WorldBakedColors colors, PackedFontAtlasCatalog? text, WorldPickMapBuilder picks, WorldShapeIsolation? isolation = null) {
        m_emittedAssets.Clear();
        m_emittedAssets.AddRange(collection: m_assets);
        m_emittedOffsets.Clear();
        m_emittedOffsets.AddRange(collection: m_offsets);

        m_isolation = isolation;
        // The isolation, the materials and the static copies an emit places are read by every copy's row.
        m_wakeAll = true;
        CopiesChanged();
        m_slots.Clear();
        m_materials.Clear();
        for (var index = 0; (index < m_assets.Count); index++) {
            var creation = m_assets[index];
            var document = creation.EngineDocument;
            var slot = m_offsets[index];
            var isolated = isolation?.HiddenFor(creation.Id, document);
            var palette = m_retained.Ids(creation: creation, kind: RigidPalette);

            WorldPlacementStamper.FillPalette(builder, colors, document, tint: null, ids: palette, pool: (slot, 1f), hidden: isolated);

            m_materials.Add(item: palette[Math.Clamp((creation.Mesh?.Material ?? 0), 0, (palette.Length - 1))]);
            picks.Materials(creation.Id, palette);
            var first = builder.InstanceCount;
            // The palette just registered runs to the builder's material count.
            var paletteBase = (builder.MaterialCount - palette.Length);

            if (m_retained.TryReplay(builder: builder, held: out var held, key: WorldStaticPalettes.EmissionKey.Template(creation: creation, hidden: isolated, slot: slot, text: text), owner: creation, paletteBase: paletteBase)) {
                for (var surface = 0; (surface < held.Surfaces); surface++) { m_slots.Add(item: (slot + surface)); }
            } else {
                EmitTemplate(builder: builder, colors: colors, creation: creation, isolated: isolated, palette: palette, paletteBase: paletteBase, slot: slot, text: text);
            }
            picks.Instances(first, builder.InstanceCount, TemplateTarget(creation: creation));
        }
        EmitStaticAssets(builder: builder, colors: colors, isolation: isolation, picks: picks, text: text);
    }

    // Keep the closure-bearing rebuild out of the retained-template path.
    private void EmitTemplate(SdfProgramBuilder builder, WorldBakedColors colors, PackedFontAtlasCatalog? text, int[] palette, int paletteBase, WorldPrototype creation, int slot, bool[]? isolated) {
        var document = creation.EngineDocument;
        var mark = builder.MarkEmission();
        var firstSurface = m_slots.Count;
        var materials = new Dictionary<(int Shape, int Material), int>();

        int MaterialFor(ShapeDocument shape) {
            var key = (shape.Id, (shape.Material ?? 0));

            if (!materials.TryGetValue(key: key, value: out var material)) { material = WorldPlacementStamper.MaterialForShape(builder, palette[Math.Clamp(key.Item2, 0, (palette.Length - 1))], shape, 1, rigid: true); materials.Add(key: key, value: material); }
            return material;
        }
        var shapes = (document.Shapes ?? []);

        if ((shapes.Count == 0) && (document.TextRuns is not { Count: > 0 })) { return; }
        var hasGlass = shapes.Any(predicate: shape => document.IsGlassShape(shape: shape));
        var mixed = (hasGlass && shapes.Any(predicate: shape => !document.IsGlassShape(shape: shape)));

        EmitSurface(slot, hidden: (mixed ? shapes.Select(selector: (shape, index) => (document.IsGlassShape(shape: shape) || (isolated?[index] ?? false))).ToArray() : isolated), textRuns: ((isolated is null) && (!hasGlass || mixed)));
        if (mixed) { EmitSurface((slot + 1), hidden: shapes.Select(selector: (shape, index) => (!document.IsGlassShape(shape: shape) || (isolated?[index] ?? false))).ToArray(), textRuns: false); }
        // A per-shape material registers more palette rows. Such a template stays on the normal emission path;
        // the retained-emission contract deliberately names only materials registered before its mark.
        m_retained.Retain(owner: creation, emission: ((builder.MaterialCount == mark.Materials)
            ? new WorldStaticPalettes.PlacedEmission(Draws: [], Key: WorldStaticPalettes.EmissionKey.Template(creation: creation, hidden: isolated, slot: slot, text: text), Program: builder.RetainEmission(mark: mark, paletteBase: paletteBase), Surfaces: (m_slots.Count - firstSurface), Volumes: [])
            : null));
        void EmitSurface(int surfaceSlot, bool[]? hidden, bool textRuns) {
            m_slots.Add(item: surfaceSlot);
            WorldPlacementStamper.EmitRootSurface(builder, document, surfaceSlot, hidden, textRuns, text, MaterialFor,
                run => palette[Math.Clamp((run.Material ?? 0), 0, (palette.Length - 1))], glass: (hasGlass && (!mixed || (surfaceSlot != slot))));
        }
    }

    // The awake set, as the stamp pool keeps one (WorldCreationInstances.Awake): a pack reads only the bodies something
    // woke. The invariant: a body's copy row stands until its body's presented inputs move (the source's journal), a
    // state cell its lanes read moves (m_stateWatch), or its root follower is still settling (PackBody keeps it awake);
    // a reconcile, an emit, the first pack, another source or door set, or a pack its caller says owes everything reads
    // every body. A source that keeps no journal has every body read every pack.
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_awake = new();
    private bool m_wakeAll = true;
    private int[] m_visits = [];
    private readonly Dictionary<int, int> m_bodyAt = [];
    private readonly WorldBodyChangeCursor m_bodyCursor = new();
    private readonly List<int> m_changedBodies = [];
    private readonly WorldLeaseWatch m_stateWatch = new();
    private readonly List<int> m_changedCopies = [];

    private long m_copiesRevision;
    private IWorldStampSource? m_packedSource;
    private IReadOnlyList<WorldPortalStraddle.Door>? m_packedDoors;
    private bool m_packed;

    /// <summary>Gets the indices into <see cref="Copies"/> of the body copies whose row the latest <see cref="Pack"/>
    /// rewrote.</summary>
    public IReadOnlyList<int> ChangedCopies => m_changedCopies;
    /// <summary>Gets a counter that moves whenever <see cref="Copies"/> changes other than by a row
    /// <see cref="ChangedCopies"/> names: a reconcile's membership, or the static copies an emit places.</summary>
    public long CopiesRevision => m_copiesRevision;

    // The copies changed other than by a row a pack rewrote. The rows the last pack named belong to the roster it read,
    // so they are forgotten with it: ChangedCopies never names a row Copies does not hold.
    private void CopiesChanged() {
        m_copiesRevision++;
        m_changedCopies.Clear();
    }

    /// <summary>Gets the number of bodies the latest <see cref="Pack"/> read: every rigid body on a pack that owes them
    /// all, otherwise only those something woke.</summary>
    public int VisitCount { get; private set; }

    /// <summary>Writes identity template poses and supplies current per-copy roots without touching the program. A pack
    /// reads only the bodies something woke unless it owes them all.</summary>
    /// <param name="transforms">The whole shared dynamic-transform table, at least <see cref="SdfSlotSeats.End"/> rows of
    /// <see cref="Seats"/> long.</param>
    /// <param name="source">The world the bodies' poses, lanes and doors are read from.</param>
    /// <param name="moved">The frame's moved set: one owing the whole table has every template row and body written
    /// again, and any other is owed each template row this pack changes.</param>
    /// <param name="parkPosition">Where a row no seat holds parks (<see cref="SdfEmitContext.ParkPosition"/>).</param>
    /// <param name="deltaSeconds">The seconds the frame advances each body's root follower by.</param>
    /// <exception cref="ArgumentNullException"><paramref name="moved"/> is <see langword="null"/>.</exception>
    public void Pack(Span<DynamicTransform> transforms, IWorldStampSource source, SdfMovedTransforms moved, Vector3 parkPosition, float deltaSeconds = 0) {
        ArgumentNullException.ThrowIfNull(argument: moved);

        CollectState(source: source);
        PackCollected(transforms: transforms, source: source, moved: moved, parkPosition: parkPosition, deltaSeconds: deltaSeconds);
    }

    // Take the journal cursor before a pose worker can acquire a new slot. Held slots are stable throughout
    // the fork, but a first acquisition can advance the mirror's revision.
    internal void PackBesidePoses(Span<DynamicTransform> transforms, IWorldStampSource source, SdfMovedTransforms moved, Vector3 parkPosition,
        float deltaSeconds, JobPool jobs, IJobPartitions poses, int partitions) {
        var fork = default(JobPool.ForkOperation);

        CollectState(source: source);
        jobs.Open(body: poses, fork: ref fork, jobClass: JobClass.Frame, partitions: partitions);
        try {
            PackCollected(transforms: transforms, source: source, moved: moved, parkPosition: parkPosition, deltaSeconds: deltaSeconds);
        } finally {
            jobs.Join(fork: ref fork);
        }
        WorldCreationWork.ProcessWork.Count(kind: WorldCreationWork.PacksOverlapped);
    }

    private void CollectState(IWorldStampSource source) =>
        m_wakeAll |= !m_stateWatch.Collect(mirror: source.StateMirror, woken: m_awake);

    private void PackCollected(Span<DynamicTransform> transforms, IWorldStampSource source, SdfMovedTransforms moved, Vector3 parkPosition, float deltaSeconds) {
        var doors = WorldPortalStraddle.Doors(definition: source.Definition);
        var first = !m_packed;
        var whole = (moved.Everything || m_wakeAll || first || !ReferenceEquals(objA: source, objB: m_packedSource) || !ReferenceEquals(objA: doors, objB: m_packedDoors));

        // Rows no seat holds park before any template writes its own seat: under a pool or a composition, its pack parked
        // them already, and this finds none.
        _ = m_slotSeats.ParkUnheld(moved: moved, parkPosition: parkPosition, table: transforms, whole: first);
        m_wakeAll = false;
        m_packed = true;
        m_packedSource = source;
        m_packedDoors = doors;
        m_changedCopies.Clear();
        m_changedBodies.Clear();
        if (m_bodyCursor.TryCollect(bodies: m_changedBodies, source: source)) {
            foreach (var body in m_changedBodies) {
                if (m_bodyAt.TryGetValue(key: body, value: out var at)) { _ = m_awake.Add(index: at); }
            }
        } else {
            whole = true;
        }

        var anyMoved = false;

        if (whole || m_templatesOwed) {
            m_templatesOwed = false;
            PackTemplates(moved: moved, transforms: transforms);
        }
        if (whole) {
            if (m_hasBodyVolumes || (m_rootVolumes.Count > 0)) {
                m_rootVolumes.Clear();
                m_volumesDirty = true;
            }
            m_awake.Clear();
            for (var index = 0; (index < m_bodies.Count); index++) {
                anyMoved |= PackBody(deltaSeconds: deltaSeconds, doors: doors, index: index, source: source, volumes: true);
            }

            VisitCount = m_bodies.Count;
        } else {
            // A body its pack keeps awake goes into the set again, so the visits are taken first.
            var count = m_awake.Drain(members: ref m_visits);

            foreach (var index in m_visits.AsSpan(length: count, start: 0)) {
                if (index < m_bodies.Count) {
                    anyMoved |= PackBody(deltaSeconds: deltaSeconds, doors: doors, index: index, source: source, volumes: false);
                }
            }

            VisitCount = count;
        }
        PackRiding(source: source, whole: whole);
        PackPreviews();
        StepFormPlays(deltaSeconds: deltaSeconds);
        m_formsArmed = true;
        if (anyMoved) {
            m_poseRevision++;
        }
    }

    // Reads one body into its copy's row, rewritten in place. Returns whether the row changed. The root volumes are
    // gathered only on a pack that reads every body, since what they hold moves only with the roster or the isolation.
    private bool PackBody(int index, IWorldStampSource source, float deltaSeconds, IReadOnlyList<WorldPortalStraddle.Door> doors, bool volumes) {
        var body = m_bodies[index];
        var settles = false;

        if (!m_targets.TryGetValue(key: body.BodyIndex, value: out var target) || (target.Prototype != body.Creation.Id)) {
            target = new WorldPickTarget(null, body.BodyIndex) { CreationSlots = 1, Prototype = body.Creation.Id };
            m_targets[body.BodyIndex] = target;
        }
        var position = source.Position(index: body.BodyIndex);
        var orientation = source.Orientation(index: body.BodyIndex);

        if (!m_motion.TryGetValue(key: body.BodyIndex, value: out var motion)) { m_motion.Add(key: body.BodyIndex, value: motion = new()); }
        motion.Reads.Bind(mirror: source.StateMirror, bodyIndex: body.BodyIndex);
        motion.Reads.Arrive(first: body.Creation, second: body.Look);
        var lanes = WorldLookLaneEvaluator.EvaluateLanes(expressions: body.Look.Motion.Lanes, reads: motion.Reads);

        if (WorldDynamicsResponse.TryResolveResponse(rows: source.Definition.Dynamics, name: body.Look.Motion.Dynamics, response: out var response)) {
            var address = source.EntityAddress(index: body.BodyIndex);
            var epoch = source.PoseEpoch(index: body.BodyIndex);
            var crossings = source.Carries.Epoch(index: body.BodyIndex);

            if ((motion.Address == address) && (motion.Epoch == epoch) && (motion.CarryEpoch != crossings)) {
                if (source.Carries.TrySince(index: body.BodyIndex, since: motion.CarryEpoch, carry: out var carry)) {
                    motion.Position.Carry(rotation: carry.Rotation, translation: carry.Translation);
                    motion.Orientation.Carry(rotation: carry.Rotation);
                } else { motion.Epoch = -1; }
            }
            motion.CarryEpoch = crossings;
            if ((motion.Address != address) || (motion.Epoch != epoch)) { motion.Position.Reseed(); motion.Orientation.Reseed(); motion.Address = address; motion.Epoch = epoch; }
            (position, orientation) = SecondOrderPoseFollower.StepPose(deltaSeconds: deltaSeconds, orientation: ref motion.Orientation, position: ref motion.Position, response: in response, targetOrientation: orientation, targetPosition: position);
            settles = true;
        }
        var asset = m_indices[body.Creation.Id];
        var hidden = m_isolation?.HiddenFor(body.Creation.Id, body.Creation.EngineDocument);
        var firstSlot = m_offsets[asset];
        var endSlot = (firstSlot + m_assetSlots[asset]);
        var previous = m_copies[index];
        var addressKey = source.EntityAddress(index: body.BodyIndex);

        NoteOccupant(address: addressKey, body: body, copy: previous, motion: motion);
        var epochKey = source.PoseEpoch(index: body.BodyIndex);
        var motionIdentity = (((previous.MotionIdentity is ValueTuple<WorldPickTarget, WorldEntityAddress, int> key) && ReferenceEquals(objA: key.Item1, objB: target) && (key.Item2 == addressKey) && (key.Item3 == epochKey))
            ? previous.MotionIdentity : (target, addressKey, epochKey));
        var otherSlots = ((endSlot > (firstSlot + 1))
            ? (((previous.OtherAssetSlots.Count == 1) && (previous.OtherAssetSlots[0] == (firstSlot + 1))) ? previous.OtherAssetSlots : new[] { (firstSlot + 1) }) : []);
        var transform = new DynamicTransform(Lanes: lanes, Orientation: orientation, Position: position) { MaterialScale = body.Scale };
        var mesh = (((hidden is null) && (body.Creation.Mesh is { } authored)) ? WorldPlacementStamper.MeshOf(mesh: authored) : null);
        var material = ((asset < m_materials.Count) ? m_materials[asset] : 0);
        var clip = WorldPortalStraddle.Clip(doors: doors, center: position, radius: (m_reaches[asset] * body.Scale), firstSlot: 0, slotCount: 1);

        // The body's row is rewritten in place: a moving body allocates nothing. Its pose reaches its draws through its
        // root slot's row, which the composition seats from the copies this names, so a body that only moved names its
        // copy without moving the copy's revision (SdfMeshInstance.Revision).
        var changed = previous.Update(firstSlot, target, motionIdentity, transform, body.Scale, true, clip, mesh, material, otherSlots);

        if (changed) { m_changedCopies.Add(item: index); }
        m_stateWatch.Index(holder: index, lease: motion.Reads);
        // A root follower is read again while it still moves the row; a frame that advances no time cannot tell.
        if (settles && (changed || (deltaSeconds <= 0f))) { _ = m_awake.Add(index: index); }
        if (volumes && m_hasBodyVolumes) {
            var volumeCount = (body.Creation.EngineDocument.Volumes?.Count ?? 0);

            for (var volumeIndex = 0; (volumeIndex < volumeCount); volumeIndex++) {
                if (!WorldShapeIsolation.TryAdmitVolume(creation: body.Creation.EngineDocument, hidden: hidden, parentIndex: out var parentIndex, position: volumeIndex, volume: out var volume)) { continue; }

                var parent = ((parentIndex >= 0) ? body.Creation.EngineDocument.Shapes![parentIndex] : null);

                m_rootVolumes.Add(item: (index, volume.ToVolume(dynamicSlot: 0, origin: ((parent?.Position.Value ?? Vector3.Zero) * body.Scale), rotation: (parent?.Rotation.Value ?? Quaternion.Identity), scale: body.Scale)));
            }
        }

        return changed;
    }

    /// <summary>Gets the bodies the catalogue copies, in no order.</summary>
    public IReadOnlyCollection<int> Bodies => m_liveBodies;
    /// <summary>Returns whether this live body is represented by a rigid copy.</summary>
    public bool ContainsBody(int body) => m_liveBodies.Contains(item: body);
    /// <summary>Resolves a rigid body's authored part in its current root pose.</summary>
    public bool TryPartPose(int body, string partId, IWorldStampSource? source, out SdfAnchor pose) {
        if (!TryStampOf(body: body, stamp: out var stamp) || !CreationPartCompiler.Compile(document: stamp.Creation.Document).TryResolve(partId: partId, transformSlot: out var shape)) { pose = default; return false; }
        return TryShapePose(body, stamp.Creation.EngineDocument.Shapes![shape].Id, source, out pose);
    }
    /// <summary>Resolves a rigid shape or root without allocating shape transforms.</summary>
    public bool TryShapePose(int body, int? shapeId, IWorldStampSource? source, out SdfAnchor pose) {
        if (!TryStampOf(body: body, stamp: out var stamp)) { pose = default; return false; }
        var copy = CopyOf(body: body);

        if ((copy is null) && (source is null)) { pose = default; return false; }
        var position = (copy?.Transform.Position ?? source!.Position(index: body));
        var orientation = (copy?.Transform.Orientation ?? source!.Orientation(index: body));
        var shape = ((shapeId is null) ? null : ShapeOf(creation: stamp.Creation.EngineDocument, shapeId: shapeId.Value));

        pose = new SdfAnchor((position + Vector3.Transform(((shape?.Position.Value ?? Vector3.Zero) * stamp.Scale), orientation)), Quaternion.Normalize(value: (orientation * (shape?.Rotation.Value ?? Quaternion.Identity))));
        return true;
    }
    /// <summary>Returns whether a rigid body publishes a part.</summary>
    public bool TryPartSlot(int body, string partId, out int slot) {
        if (TryStampOf(body: body, stamp: out var stamp) && CreationPartCompiler.Compile(document: stamp.Creation.Document).TryResolve(partId: partId, transformSlot: out _)) { return TryRootSlot(body: body, slot: out slot); }
        slot = -1; return false;
    }
    /// <summary>Finds a live copy's packed root slot.</summary>
    public bool TryRootSlot(int body, out int slot) {
        if (CopyOf(body: body) is { } copy) { slot = copy.FrameSlot; return true; }
        slot = -1; return false;
    }

    // The live copy of a body, or null when it has none or no pack has written its row yet.
    private SdfMeshInstance? CopyOf(int body) => ((m_bodyAt.TryGetValue(key: body, value: out var at) && (at < m_copies.Count) &&
        (m_copies[at].Identity is WorldPickTarget { BodyIndex: var found }) && (found == body))
        ? m_copies[at]
        : null);
    private static ShapeDocument? ShapeOf(CreationDocument creation, int shapeId) {
        if (creation.Shapes is not { } shapes) { return null; }
        for (var index = 0; (index < shapes.Count); index++) {
            if (shapes[index].Id == shapeId) { return shapes[index]; }
        }

        return null;
    }
    // The body's stamp, or false when the body has none; its creation is never null on a true answer.
    private bool TryStampOf(int body, out WorldCreationInstances.BodyStamp stamp) {
        if (m_bodyAt.TryGetValue(key: body, value: out var at) && (m_bodies[at].Creation is not null)) { stamp = m_bodies[at]; return true; }
        stamp = default; return false;
    }
}
