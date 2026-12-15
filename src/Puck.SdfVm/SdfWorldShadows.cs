using System.Numerics;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>
/// A world's one shadow solution, which every view of its residency reads and none draws: the cascade set's entries
/// (<see cref="SdfMeshShadowCascades"/>) kept as layers the residency's upload draws, ahead of every view's submission, so a
/// world shown on many screens pays for each place's shadows once, however many views look at it.
/// <para>The cover entry (<see cref="SdfMeshShadowCascades.CoverEntry"/>) is drawn along a landing particle field's
/// velocity rather than a light's, and is kept, scheduled, redrawn and retired as the light entries are: it holds every
/// caster the frame draws, glass among them, and follows what moves by rectangles. Its readers are the views and glass
/// passes (<c>surface.sheltered</c>), the particle pass and the listener's shelter, which the upload reads back from a
/// window of the layer about the listener (<see cref="SdfListenerShelter"/>).</para>
/// <para>The entries are anchored to the world, never to the way a camera faces: the near, far, secondary and cover
/// entries are held by anchors, each eye-centred on one view and snapped to cells of an eighth of each entry's reach, and every view of
/// the world reads the anchor whose near cell holds its eye, a view in a cell no anchor holds taking one of its own, up to
/// <see cref="MaxAnchors"/> and while the memory account has room for its layers, past which it reads the anchor nearest
/// it. The distant entry is one for the world, centred on its first shadowed view: its reach spans a place of a kilometre
/// and more from anywhere in it.</para>
/// <para>Every entry is cached: its layers are drawn whole only when the light turns past the entry's tolerance, its eye
/// crosses into another cell or its texels change; between those, every entry draws again by rectangles what changed.
/// A whole redraw is drawn in shares, each a part of the draw list, and the world schedules every entry's shares together:
/// each upload draws the shares that fit <see cref="UploadVertices"/>, in order of the redraws already under way, the
/// entries no view has seen drawn yet, the anchor, and the entry (far, near, secondary, distant), so a world first shown
/// draws its shadows over several frames, the place the player stands in first, and never in one hitch. An entry's shares
/// follow the vertices its last redraw measured (the selection's vertex words), never fewer than the authored rate asks.
/// A redraw of an entry no view reads, or one of a single share, draws into the entry's own layers; one of a standing entry
/// spread over several shares draws into a pair of layers lent from the world's spares, which takes the entry's place when
/// its last share lands, the entry's old pair returning to the spares. Spares no redraw has used for a while are given
/// back, and the spares with the pairs lent never pass two.</para>
/// <para>Every drawing of one entry (a share, a rectangle, its glass extinction) selects into one storage
/// (<see cref="SdfMeshOcclusion.Storage"/>), since an upload records them one after another.</para>
/// <para>Between redraws the near, far and secondary entries follow what moves by rectangles: every draw record a staging
/// changes reports the box it held and the box it holds (<see cref="Moved"/>). A change whose box has moved less than the
/// finest standing entry's texel since it was last judged costs one comparison; the rest are judged by each entry against
/// where it last drew the caster and, once it has moved a texel of that entry's, owe the rectangles where it was and where
/// it is, merged into at most <see cref="MaxRectangles"/>; the upload clears and draws every caster inside each rectangle
/// again through a viewport of its own. A still world draws nothing; a walking player costs the rectangles its body's
/// shadow sweeps; a grass blade swaying less than a texel costs nothing. The distant entry holds the static scene
/// alone and follows only its casters' changes (<see cref="CasterChanged"/>): a caster added, removed or changed, which
/// the tables' staging names once with the boxes it held and holds, owes those rectangles, so a construction edit or a
/// thinned copy redraws its own rectangles of the map, while a tier swap, an eviction or a moving body owes it
/// nothing.</para>
/// <para>Invariant: a layer is read only through the camera it was drawn from. One door enforces it: <see cref="Decide"/>
/// chooses every entry's work for the upload about to be submitted, the cameras readers read after it and the layers
/// they bind (<see cref="ViewOf"/>), <see cref="Record"/> draws exactly that work into the upload's command buffer, which
/// the residency submits ahead of every view, and <see cref="Submitted"/> commits it; a camera no submitted upload drew is
/// never read, and a layer a redraw is still drawing into is never bound.</para>
/// <para>Every image rests in the shader-readable layout between uploads; the upload moves each one it writes to the depth
/// attachment layout and back, so a view's submission samples them without a transition of its own. Every layer and
/// extinction buffer is held under one fixed reservation in the process's memory account, which a new anchor and a spare
/// pair must fit before they are made; an anchor no view reads gives its layers back when the account asks for room.</para>
/// </summary>
internal sealed class SdfWorldShadows : IDisposable {
    /// <summary>The most anchors one world holds: the places its views look at that each hold near, far and secondary
    /// entries of their own.</summary>
    public const int MaxAnchors = 8;
    /// <summary>The most rectangles one entry redraws in one upload; more moved boxes merge into these.</summary>
    public const int MaxRectangles = 4;
    /// <summary>The distance, in an entry's texels, a caster moves across the entry's plane or along its light before the
    /// entry draws it again: below a texel its shadow cannot be told from the one the entry holds.</summary>
    public const float MoveTexels = 1f;
    /// <summary>The vertices one upload's whole redraws rasterize together, by the shares' measured vertices: a share
    /// past it waits for a later upload, though every upload draws at least one share.</summary>
    public const long UploadVertices = 4_000_000L;
    /// <summary>The vertices one entry's rectangles are expected to rasterize in one upload, by the vertices its
    /// rectangles have measured a texel: rectangles past it wait for a later upload, though an entry owing any draws at
    /// least one.</summary>
    public const long RectangleVertices = (UploadVertices / 2L);
    /// <summary>The share of the softest penumbra the surface pass draws (<see cref="SdfKernelInterfaces.MeshShadowFilterTexels"/>
    /// texels of radius, narrower where the light is small or the caster near) that a held layer's shadows may lag the
    /// light's turn by, with one texel besides, before an entry with no authored tolerance is drawn again.</summary>
    public const float PenumbraShare = 0.25f;
    // The most pairs of layers the spares hold and lend at once: the standing entries one world redraws together.
    private const int MaxSparePairs = 2;
    // The uploads an anchor no view reads keeps its layers for: past the slowest rate a view renders at below the display
    // (a view rated below it reads its anchor only on the uploads that render it, so an anchor unread by one upload is
    // often read by the next), and no longer, whatever room the pool shows, since a device allocation is charged to the
    // process's commit as host memory is.
    private const ulong AnchorKeptUploads = 16;
    // The uploads the spare pairs are kept for once no redraw has used one: a far or distant redraw borrows one every few
    // seconds under a turning light, and giving them back sooner would allocate them again at once.
    private const ulong SpareKeptUploads = 240;
    // The texels a moved box's footprint is widened by on each side: rasterization covers a pixel whose centre a triangle
    // holds, and the bake's coarser levels stand a little proud of the box.
    private const int RectanglePad = 2;
    // The drawings an entry may record: its whole layer (a redraw or a share of one), its glass extinction, and one per
    // rectangle.
    private const int WholeKind = 0;
    private const int OpticalKind = 1;
    private const int FirstRectangleKind = 2;
    private const int Kinds = (FirstRectangleKind + MaxRectangles);
    private const int OcclusionSets = 2;
    // The phase the selection emits glass extinction draws into (SdfKernelInterfaces.MeshShadowPhases).
    private const int GlassPhase = 4;
    // The bits of a whole drawing's measurement tag that hold the shares its redraw takes (SdfMeshOcclusion.MaxSlices).
    private const int SliceBits = 9;

    private static IReadOnlyList<string> EntryNames => SdfMeshShadowCascades.EntryNames;
    // The depth, in metres, a texel's caster stands in front of the listener by before the listener's shelter counts it:
    // the cover entry's receivers' constant bias, and a step more for the texel's own depth across its width.
    private const float ShelterBias = 0.1f;

    /// <summary>Gets the descriptor pool one entry allocates its sets from: per kind of drawing and ring slot a mesh set,
    /// a glass extinction set and the selection's sets, then a block-reduction set and a window set per slot.</summary>
    public static GpuDescriptorPoolSizes EntryPoolSizes { get; } = PoolSizesOfEntry();
    /// <summary>Gets the entries whose pools the tables reserve at construction, since the world cannot shadow without
    /// them: the distant entry and the first anchor's near, far, secondary and cover entries.</summary>
    public static int ReservedEntries => (1 + AnchorEntries);
    // The entries an anchor holds (Anchor.Entries), and the pools they create.
    private const int AnchorEntries = 4;
    private static readonly GpuDescriptorPoolSizes[] AnchorPools = [EntryPoolSizes, EntryPoolSizes, EntryPoolSizes, EntryPoolSizes];

    private static GpuDescriptorPoolSizes PoolSizesOfEntry() {
        var sizes = default(GpuDescriptorPoolSizes);

        for (var set = 0; (set < (Kinds * SdfWorldTables.FrameRingSize)); set++) {
            sizes += GpuDescriptorPoolSizes.ForGroups(groups: SdfWorldTables.PipelineLayouts.Mesh.Groups);
            sizes += GpuDescriptorPoolSizes.ForGroups(groups: SdfWorldTables.PipelineLayouts.Mesh.Groups);
            for (var phase = 0; (phase < OcclusionSets); phase++) {
                sizes += GpuDescriptorPoolSizes.ForGroups(groups: SdfWorldTables.PipelineLayouts.MeshOcclusion.Groups);
            }
        }
        for (var slot = 0; (slot < SdfWorldTables.FrameRingSize); slot++) {
            sizes += GpuDescriptorPoolSizes.ForGroups(groups: SdfWorldTables.PipelineLayouts.ShadowBlocks.Groups);
            sizes += GpuDescriptorPoolSizes.ForGroups(groups: SdfWorldTables.PipelineLayouts.ShadowWindow.Groups);
        }
        return sizes;
    }

    private readonly SdfWorldTables m_tables;
    private readonly GpuDeviceServices m_gpu;
    private readonly List<Anchor> m_anchors = [];
    private readonly Entry m_distant;
    private readonly IGpuBuffer m_counters;
    private readonly IGpuRenderPass m_loadPass;
    private readonly byte[] m_block = new byte[SdfFrameBlock.SizeBytes];
    private readonly MemoryAccount.DeviceReservation m_reservation;
    private int m_layerRung;
    private readonly List<Pair> m_spares = [];
    private readonly List<Entry> m_candidates = [];
    // Each entry index's latest measured whole redraw, in vertices: the first redraw of another anchor's entry of that
    // index takes its shares from it. Zero while none is measured.
    private readonly long[] m_indexVertices = new long[SdfMeshShadowCascades.MaxEntries];
    private bool m_disposed;

    // The decision for the upload about to be submitted (Decide): the frame it was made for, whether it stands, and
    // whether the upload that records it was submitted this frame, after which no reader of the frame may see another.
    private SdfFrame? m_decidedFrame;
    private bool m_decided;
    private bool m_frozen;
    // The audience the casters are selected for (SdfMeshAudience): the residency's own while every view of the decided
    // frame is its own viewers', and the neutral draws alone while any view draws for another audience, since every view
    // reads the one set of layers. A switch changes only the own-only casters (RefreshOwnCasters).
    private byte m_casterAudience;
    private long m_castersChanged;
    private ulong m_uploads;
    // Each view's anchor, -1 for none, and the cascade set it reads; the cascade set of a view with no anchor is empty.
    private int m_viewCount;
    private int[] m_viewAnchors = [];
    // Assign's scratch: each view's anchor before the upload's assignment.
    private int[] m_previousAnchors = [];
    private SdfMeshShadowCascades[] m_viewReaders = [];
    // Each view's read key as of the latest decision (ReadKeyOf) and the revision that moves when it changes
    // (ContentRevisionOf).
    private ulong[] m_viewReads = [];
    private long[] m_viewRevisions = [];
    private long m_contentRevision;
    private long m_bindingRevision;
    // The upload a spare pair was last lent or given back in: spares no redraw has used for SpareKeptUploads uploads are
    // given back (Decide).
    private ulong m_sparesUsedAt;
    // The bytes every layer and extinction buffer holds, which the reservation holds.
    private long m_bytes;
    // Counts each optional layer, extinction buffer or listener window missed under memory pressure.
    private long m_memoryWaits;
    // Where a caster last stood, by StampedIndexTable.IndexOfSigned of its key. Rigid rows share their slot's
    // nonnegative key; a standalone row takes its complement.
    private readonly StampedIndexTable<SdfMeshBox> m_judged = new();
    private float m_finestTexel;
    // What the stagings reported, for the report: the changes reported, those no box bounds, and those handed to the
    // entries.
    private long m_movedChanges;
    private long m_movedUnbounded;
    private long m_movedJudged;
    // The static casters' changes the stagings reported (CasterChanged), and those no box bounds.
    private long m_casterChanges;
    private long m_casterUnbounded;
    private long m_redrawSerial;

    /// <summary>Initializes a new instance of the <see cref="SdfWorldShadows"/> class: the distant entry, the render pass
    /// that loads a layer and the reservation its layers are held under; anchors are made as views need them, and layers
    /// when an entry is first drawn.</summary>
    /// <param name="tables">The tables whose upload draws the layers, whose device creates them and whose pipelines draw.</param>
    /// <param name="gpu">The tables' counted device services.</param>
    internal SdfWorldShadows(SdfWorldTables tables, GpuDeviceServices gpu) {
        m_tables = tables;
        m_gpu = gpu;

        var ring = SdfWorldTables.FrameRingSize;

        using var scope = new GpuCreationScope();

        // The work counters the shadow pipelines bind; every block disables counting (GpuKernelCounters.DisabledRow), so
        // they are never written.
        m_counters = scope.Own(created: gpu.BufferFactory.CreateDeviceLocal(name: Name(part: "counters"), sizeBytes: 256, usage: GpuBufferUsage.Storage));
        m_loadPass = scope.Own(created: gpu.RenderPassFactory.Create(
            description: SdfMeshRasterPass.ShadowRenderPass with { Depth = SdfWorldPackage.MeshShadowDepthAttachment with { Load = GpuAttachmentLoad.Load } },
            name: Name(part: "retained depth")));
        m_reservation = scope.Own(created: tables.Grant.Selector.ReserveShadowLayers(Name(part: "layers").MemoryOwner(), tables.ShadowPool));
        m_distant = scope.Own(created: new Entry(index: SdfMeshShadowCascades.DistantEntry, owner: this, ring: ring, anchor: 0));
        m_drew = new bool[ring];
        m_shelterSlots = new ShelterSlot[ring];
        for (var slot = 0; (slot < ring); slot++) { m_shelterSlots[slot] = new ShelterSlot(); }
        scope.Complete();
    }

    /// <summary>Gets the revision of what the layers hold: one more for every upload that draws a layer whole, completes a
    /// redraw or redraws a rectangle, so a pass that samples them folds it into its signature and renders again exactly when
    /// what it would read changes.</summary>
    public long ContentRevision => m_contentRevision;
    /// <summary>Returns the revision of what one view's pass reads of the layers: one more for every decision after which
    /// the view reads another anchor or entry, or an entry it reads changed (as <see cref="ContentRevision"/> counts
    /// changes), and for every release of the layers. A layer only other views read leaves it standing.</summary>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>.</param>
    /// <returns>The revision, or <see cref="ContentRevision"/> for a view no decision has seen.</returns>
    public long ContentRevisionOf(int view) => (((view >= 0) && (view < m_viewCount)) ? m_viewRevisions[view] : m_contentRevision);
    /// <summary>Gets the device bytes every layer and glass extinction buffer of the world's shadows holds.</summary>
    public long Bytes => m_bytes;
    /// <summary>Gets whether every entry views read stands: each has drawn its layers and owes no redraw, share, rectangle
    /// or glass extinction, so the next upload of a frame that moves nothing draws no shadow.</summary>
    public bool Stands {
        get {
            if (!m_distant.Stands) { return false; }
            foreach (var anchor in m_anchors) {
                foreach (var entry in anchor.Entries) {
                    if (!entry.Stands) { return false; }
                }
            }
            return true;
        }
    }

    /// <summary>Returns the cascade set a view of the frame reads: the entries of its anchor and the world's distant entry,
    /// each through the camera its layers were drawn from, or none for a view that skips shadows.</summary>
    /// <param name="frame">The frame the tables hold.</param>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>.</param>
    /// <returns>The set.</returns>
    public SdfMeshShadowCascades CascadesOf(SdfFrame frame, int view) {
        ArgumentNullException.ThrowIfNull(argument: frame);
        Decide(frame: frame);

        return (((view >= 0) && (view < m_viewCount)) ? m_viewReaders[view] : default);
    }
    /// <summary>Returns the revision of the images and buffers a view's pass binds: one more whenever a layer an entry's
    /// readers bind is replaced (an allocation, a redraw whose lent layers take the entry's place) or a buffer is, and
    /// another whenever the view reads another anchor, so the view's pass set writes them again before it binds them.</summary>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>.</param>
    /// <returns>The revision.</returns>
    public long BindingRevisionOf(int view) {
        // The low byte identifies the view's anchor. Reassigning a neighbour leaves this binding intact.
        // Every pass that binds a layer asks this first, so the time of the latest question is the latest reader's.
        m_usedAt = m_tables.Grant.Selector.Time.GetTimestamp();
        return ((m_bindingRevision << 8) | (long)(AnchorOf(view: view) + 1));
    }

    /// <summary>The seconds a world's shadows keep their layers once no upload decides them and no pass asks what it
    /// binds: a world no view shows for that long holds none, and draws them again over the first frames it is shown
    /// in, as a world first shown does.</summary>
    public const double UnseenSeconds = 8d;

    // When an upload last decided the shadows or a pass last asked what it binds, on the selector's clock; zero before
    // either. Whether the layers were given back since (Upkeep), and how often.
    private long m_usedAt;
    private bool m_unseen;
    private long m_unseenReleases;

    /// <summary>Serves the shadows of a world whether or not a frame prepares it: once neither an upload nor a pass has
    /// used them for <see cref="UnseenSeconds"/>, gives back every layer, the spare pairs included. The binding revision
    /// moves, so a pass that binds them later writes its set again, and the entries redraw as ones no upload has drawn.
    /// Called on the frame thread, from the residency's upkeep.</summary>
    internal void Upkeep() {
        if (m_disposed || m_unseen || (m_usedAt == 0) || (m_bytes == 0 && m_reservation.Peak == 0)) { return; }
        if (m_tables.Grant.Selector.Time.GetElapsedTime(startingTimestamp: m_usedAt).TotalSeconds < UnseenSeconds) { return; }
        m_unseen = true;
        m_unseenReleases++;
        foreach (var anchor in m_anchors) {
            anchor.View = -1;
            anchor.Release();
        }
        m_distant.ReleaseLayers();
        // Every lent pair came back as its redraw ended, so the spares hold them all.
        ReleaseSpares();
        _ = m_reservation.TryReserve(0L);
        Array.Fill(array: m_viewAnchors, value: -1);
        Array.Clear(array: m_viewReaders);
        for (var view = 0; (view < m_viewCount); view++) {
            m_viewReads[view] = ReadKeyOf(view: view);
            m_viewRevisions[view]++;
        }
        m_decided = false;
        m_bindingRevision++;
        m_contentRevision++;
    }
    /// <summary>Returns the image view a view's pass samples at one of the layers' bindings, or <paramref name="filler"/>
    /// for a layer that is not allocated.</summary>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>.</param>
    /// <param name="entry">The entry, from zero below <see cref="SdfMeshShadowCascades.MaxEntries"/>.</param>
    /// <param name="exit">Whether the binding is the entry's exit layer rather than its depth.</param>
    /// <param name="filler">The view a binding with no layer samples.</param>
    /// <returns>The image view.</returns>
    public nint ViewOf(int view, int entry, bool exit, nint filler) => (EntryOf(view: view, entry: entry)?.Read(exit: exit)?.Image.ImageViewHandle ?? filler);
    /// <summary>Returns the glass extinction buffer an entry a view reads holds, or <see langword="null"/> for none.</summary>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>.</param>
    /// <param name="entry">The entry, from zero below <see cref="SdfMeshShadowCascades.MaxEntries"/>.</param>
    /// <returns>The buffer, or <see langword="null"/>.</returns>
    public IGpuBuffer? OpticalOf(int view, int entry) => EntryOf(view: view, entry: entry)?.Optical;
    /// <summary>Returns the block bounds of the layers a view's pass samples for an entry (<see cref="ViewOf"/>), or
    /// <see langword="null"/> for an entry that holds no layers.</summary>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>.</param>
    /// <param name="entry">The entry, from zero below <see cref="SdfMeshShadowCascades.MaxEntries"/>.</param>
    /// <returns>The buffer, or <see langword="null"/>.</returns>
    public IGpuBuffer? BlocksOf(int view, int entry) => EntryOf(view: view, entry: entry)?.ReadBlocks;
    private int AnchorOf(int view) => (((view >= 0) && (view < m_viewCount)) ? m_viewAnchors[view] : -1);
    private Entry? EntryOf(int view, int entry) => ((entry == SdfMeshShadowCascades.DistantEntry)
        ? m_distant
        : ((AnchorOf(view: view) is var anchor and >= 0) ? m_anchors[anchor].EntryAt(index: entry) : null));

    /// <summary>Notes a change a staging made to one draw record: the box it held before, the box it holds after, each
    /// only while the draw drew something. A change whose box lies less than the finest standing entry's texel from where
    /// it stood when last handed to the entries costs nothing more; the rest are handed to each entry that follows motion,
    /// which owes the rectangles where the caster was when the entry last drew it and where it is now, once the caster
    /// has moved at least <see cref="MoveTexels"/> of that entry's texels across its plane or along its light since.</summary>
    /// <param name="key">The slot, or the complemented index of a standalone row.</param>
    /// <param name="wasLive">Whether the draw drew something before the change.</param>
    /// <param name="before">The box it was drawn by before, or <see langword="null"/> for a draw no box bounds.</param>
    /// <param name="isLive">Whether the draw draws something after the change.</param>
    /// <param name="after">The box it is drawn by after, or <see langword="null"/> for a draw no box bounds.</param>
    /// <param name="glass">Whether the draw is glass on either side of the change, whose extinction the entries then draw
    /// again.</param>
    /// <param name="rigid">Whether a slot's two boxes are one box its pose carries, every caster point moving with it, so
    /// the box's displacement bounds the caster's as a standalone row's does; a slot that is not rigid is a union, which
    /// can hide motion inside it, and owes both ends at every entry whenever it moves.</param>
    /// <param name="conceals">Whether the draw's surface moves inside a box that stands (a displaced draw,
    /// <see cref="SdfMeshDraw.Displacement"/>, or a row whose mesh or clip changed, <see cref="SdfMeshDraw.Reshapes"/>),
    /// so the change owes both ends at every entry however little its box moved.</param>
    internal void Moved(int key, bool wasLive, in SdfMeshBox? before, bool isLive, in SdfMeshBox? after, bool glass, bool rigid = false, bool conceals = false) {
        if ((wasLive && (before is null)) || (isLive && (after is null))) {
            MovedEverywhere();
            return;
        }
        m_movedChanges++;
        var was = wasLive ? before : null;
        var now = isLive ? after : null;
        var index = StampedIndexTable<SdfMeshBox>.IndexOfSigned(key: key);
        var held = m_judged.TryGetValue(index: index, value: out var previous);
        // A union can conceal motion inside it, so a slot that is no rigid box owes both ends at every entry, and so does a
        // row whose surface moves inside a box that stands (a displaced or reshaped draw, `conceals`).
        var bounded = (!conceals && ((key < 0) || rigid));

        if (bounded && (m_finestTexel > 0f) && held && (was is not null) && (now is { } next) &&
            (Displacement(in previous, in next) < (m_finestTexel * MoveTexels))) {
            return;
        }
        var judged = ((was is not null) && held && bounded) ? previous : was;

        if (now is { } box) { m_judged.Set(index: index, value: box); }
        else { m_judged.Remove(index: index); }
        m_movedJudged++;
        foreach (var anchor in m_anchors) {
            foreach (var entry in anchor.Entries) {
                entry.Note(index: index, before: judged, after: now, glass: glass, conceals: !bounded);
            }
        }
    }
    /// <summary>Gets the displacement, in metres, under which <see cref="Moved"/> takes a bounded change as costing
    /// nothing against the box it last judged the change's key by: the finest standing entry's texel times
    /// <see cref="MoveTexels"/>, or zero while no entry that follows motion stands, when every change reaches the
    /// entries.</summary>
    internal float StillDisplacement => (m_finestTexel * MoveTexels);
    /// <summary>Returns whether the entries hold a judged box for a key: what <see cref="Moved"/> measures a bounded
    /// change against.</summary>
    /// <param name="key">The slot, or the complemented index of a standalone row.</param>
    /// <param name="box">The box the entries last judged the key by.</param>
    /// <returns><see langword="true"/> when a box is held.</returns>
    internal bool TryJudged(int key, out SdfMeshBox box) => m_judged.TryGetValue(index: StampedIndexTable<SdfMeshBox>.IndexOfSigned(key: key), value: out box);
    // A bound, in metres, on how far any point of the second box lies from where the first box puts it, along any
    // direction: the centres' distance and each half axis's change.
    private static float Displacement(in SdfMeshBox first, in SdfMeshBox second) =>
        (((Vector3.Distance(value1: first.Center, value2: second.Center) + Vector3.Distance(value1: first.HalfX, value2: second.HalfX)) + Vector3.Distance(value1: first.HalfY, value2: second.HalfY)) + Vector3.Distance(value1: first.HalfZ, value2: second.HalfZ));
    /// <summary>Notes a change no box bounds: every entry that follows motion owes its whole layer.</summary>
    internal void MovedEverywhere() {
        m_movedUnbounded++;
        m_judged.Clear();
        foreach (var anchor in m_anchors) {
            foreach (var entry in anchor.Entries) { entry.OweAll(); }
        }
    }
    /// <summary>Notes a change to one of the static scene's casters (<see cref="SdfMeshDraw.SameCaster"/>), which the
    /// tables' staging names once (a caster added, removed or changed, or one landing that a drawing of the static casters
    /// may lack): the distant map, which draws the static casters alone, owes the rectangles of the box the caster held and
    /// the box it holds. A tier swap or a pose is no such change, so the map holds across them.</summary>
    /// <param name="before">The world box the caster held, or <see langword="null"/> where no static caster stood.</param>
    /// <param name="after">The world box the caster holds, or <see langword="null"/> where no static caster stands.</param>
    internal void CasterChanged(in SdfMeshBox? before, in SdfMeshBox? after) {
        m_casterChanges++;
        m_distant.OweCaster(before: in before, after: in after);
    }
    /// <summary>Notes that the flow the bent casters bend by moved (<see cref="SdfMeshDraw.Bend"/>): their surfaces move
    /// inside a box that stands, which every entry that follows motion owes, and a redraw under way owes in its own camera.
    /// The distant map draws only static casters, which never bend, so it owes nothing.</summary>
    /// <param name="bound">The world box that holds every bent caster.</param>
    internal void BentFlowed(in SdfMeshBox bound) => RedrawCaster(bound: in bound, glass: false);

    // Refresh a bounded caster whose eligibility or surface changed but whose geometry stayed in the same box.
    internal void RedrawCaster(in SdfMeshBox bound, bool glass) {
        m_movedChanges++;
        foreach (var anchor in m_anchors) {
            foreach (var entry in anchor.Entries) { entry.OweCaster(before: null, after: bound, glass: glass); }
        }
    }
    /// <summary>Notes a change to the static scene's casters no box bounds: the distant map owes its whole layer.</summary>
    internal void CastersChangedEverywhere() {
        m_casterChanges++;
        m_casterUnbounded++;
        m_distant.OweAll();
    }
    /// <summary>Decides, once for the upload about to be submitted, which anchor every view reads, what every entry draws
    /// and through which camera receivers read it after that upload. Every reader of the frame and the upload's recording
    /// share the one decision.</summary>
    /// <param name="frame">The frame the tables hold.</param>
    internal void Decide(SdfFrame frame) {
        if (m_frozen || (m_decided && ReferenceEquals(objA: m_decidedFrame, objB: frame))) {
            return;
        }

        m_decided = true;
        m_decidedFrame = frame;
        m_usedAt = m_tables.Grant.Selector.Time.GetTimestamp();
        m_unseen = false;

        var views = frame.Views.Count;
        var casters = (byte)0;

        foreach (var reader in frame.DisplayDemand.Observers) {
            if (reader.Kind == SdfDisplayDemandKind.Rendered && reader.Audience != 0) { casters = SdfMeshAudience.NeutralOnly; break; }
        }
        if (casters != m_casterAudience) {
            m_casterAudience = casters;
            m_castersChanged++;
            m_tables.RefreshOwnCasters(shadows: this);
        }
        // Keep storage across arrivals and withdrawals. Returning ordinals have no previous anchor, and must
        // never compare equal to a reader of a previous occupant just because a fresh array starts at zero.
        if (views > m_viewCount) {
            ArrayCapacity.EnsureLength(array: ref m_viewAnchors, required: views);
            ArrayCapacity.EnsureLength(array: ref m_viewReaders, required: views);
            ArrayCapacity.EnsureLength(array: ref m_viewReads, required: views);
            ArrayCapacity.EnsureLength(array: ref m_viewRevisions, required: views);
            m_viewAnchors.AsSpan(m_viewCount, views - m_viewCount).Fill(-1);
            for (var view = m_viewCount; (view < views); view++) { m_viewRevisions[view]++; }
        }
        m_viewCount = views;
        Assign(frame: frame);
        KeepSpares();

        var first = Array.FindIndex(array: m_viewAnchors, startIndex: 0, count: views, match: static anchor => (anchor >= 0));
        var distantFit = ((first >= 0) ? SdfMeshShadowCascades.Fit(frame: frame, view: first) : default);
        Span<SdfMeshShadowCascades> requested = stackalloc SdfMeshShadowCascades[MaxAnchors];
        var count = 0;
        foreach (var anchor in m_anchors) {
            if (anchor.View < 0) { continue; }
            var fit = SdfMeshShadowCascades.Fit(frame: frame, view: anchor.View, distantTexels: distantFit.DistantTexels);
            requested[count++] = fit;
            anchor.Fit = fit;
        }
        // Price all entries before making any layer. The camera snap, layer side and sampling parameters all
        // follow the admitted resolution. Every reader of the single distant map uses its actual side.
        var rung = m_tables.Grant.Selector.FitShadowLayers(m_reservation, requested[..count], distantFit.DistantTexels,
            frame.Program.HasGlassShadows, frame.Program.HasColoredGlassShadows);
        if (rung != m_layerRung) { ReleaseSpares(); }
        m_layerRung = rung;
        if (rung > 0 && first >= 0) { distantFit = Refit(frame, first, distantFit, rung); }

        m_distant.Want(fit: in distantFit, frame: frame, eye: ((first >= 0) ? frame.ViewAt(first).Camera.Position : Vector3.Zero), rank: ((first >= 0) ? m_viewAnchors[first] : 0));
        foreach (var anchor in m_anchors) {
            if (anchor.View < 0) {
                foreach (var entry in anchor.Entries) { entry.Idle(); }
                continue;
            }
            if (rung > 0) { anchor.Fit = Refit(frame, anchor.View, anchor.Fit, rung); }
            foreach (var entry in anchor.Entries) {
                entry.Want(fit: in anchor.Fit, frame: frame, eye: frame.ViewAt(anchor.View).Camera.Position, rank: anchor.Index);
            }
        }
        Schedule();

        var changes = false;

        m_finestTexel = 0f;
        foreach (var entry in Entries()) {
            changes |= entry.Finish(frame: frame, upload: m_uploads);
            if (entry.FollowsMotion && (entry.JudgedTexel is var texel and > 0f)) {
                m_finestTexel = ((m_finestTexel > 0f) ? MathF.Min(x: m_finestTexel, y: texel) : texel);
            }
        }
        for (var view = 0; (view < views); view++) {
            var at = m_viewAnchors[view];

            if (at < 0) {
                m_viewReaders[view] = default;
                continue;
            }

            var anchor = m_anchors[at];
            var readers = anchor.Fit;

            foreach (var entry in anchor.Entries) {
                readers = (readers.Holds(index: entry.Index) ? readers.WithCamera(index: entry.Index, camera: entry.ReaderAt(readers.TexelsOf(entry.Index))) : readers);
            }
            if (readers.Holds(index: SdfMeshShadowCascades.DistantEntry)) {
                readers = readers.WithCamera(index: SdfMeshShadowCascades.DistantEntry, camera: m_distant.ReaderAt(readers.DistantTexels));
            }
            m_viewReaders[view] = readers;
        }
        for (var view = 0; (view < views); view++) {
            var read = ReadKeyOf(view: view);

            if (read != m_viewReads[view]) {
                m_viewReads[view] = read;
                m_viewRevisions[view]++;
            }
        }
        if (changes) { m_contentRevision++; }
    }

    private static SdfMeshShadowCascades Refit(SdfFrame frame, int view, in SdfMeshShadowCascades requested, int rung) =>
        SdfMeshShadowCascades.Fit(frame, view, SdfResidencySelector.ShadowSide(requested.Texels, rung),
            SdfResidencySelector.ShadowSide(requested.DistantTexels, rung), SdfResidencySelector.ShadowSide(requested.CoverTexels, rung));
    // What a view's pass reads of the layers, as of the latest decision: its anchor, and each entry it holds with that
    // entry's revision, the distant map's among them.
    private ulong ReadKeyOf(int view) {
        var at = m_viewAnchors[view];
        var key = Puck.Maths.ProbeHash.Create();

        key.Add(value: (long)at);
        if (at >= 0) {
            var readers = m_viewReaders[view];

            foreach (var entry in m_anchors[at].Entries) { key.Add(value: (readers.Holds(index: entry.Index) ? entry.Revision : -1L)); }
            key.Add(value: (readers.Holds(index: SdfMeshShadowCascades.DistantEntry) ? m_distant.Revision : -1L));
        }
        return key.Value;
    }
    // Admits this upload's shares of the redraws the entries want: the redraws already under way, then the entries no
    // reader has seen drawn, then by anchor and entry, each share costing its entry's measured vertices over its shares
    // (the whole budget while unmeasured), while the upload's budget lasts and at least one. A share of a standing entry's
    // redraw not yet under way needs a spare pair, without which it waits.
    private void Schedule() {
        m_candidates.Clear();
        foreach (var entry in Entries()) {
            if (entry.Wants) { m_candidates.Add(item: entry); }
        }
        if (m_candidates.Count == 0) { return; }
        m_candidates.Sort(comparison: static (first, second) => first.Priority.CompareTo(value: second.Priority));

        var spent = 0L;
        var admitted = false;

        foreach (var entry in m_candidates) {
            var cost = entry.ShareVertices;

            if (admitted && ((spent + cost) > UploadVertices)) { continue; }
            if (!entry.Admit()) { continue; }
            spent += cost;
            admitted = true;
        }
    }
    // Chooses each view's anchor: one whose near cell already holds the view's eye; else the anchor the view held last,
    // following it; else a free anchor or a new one the memory account has room for; else, past the most anchors, the
    // anchor whose eye lies nearest.
    private void Assign(SdfFrame frame) {
        var views = frame.Views.Count;
        var previous = ArrayCapacity.EnsureScratch(array: ref m_previousAnchors, required: views);

        Array.Copy(sourceArray: m_viewAnchors, destinationArray: previous, length: views);
        foreach (var anchor in m_anchors) { anchor.View = -1; }
        m_viewAnchors.AsSpan(0, views).Fill(-1);
        foreach (var reader in frame.DisplayDemand.Observers) {
            if (!SdfMeshShadowCascades.ReadBy(frame: frame, reader: in reader)) { continue; }
            var view = reader.View;

            var eye = reader.Camera.Position;
            var cell = SdfMeshShadowCascades.CellOf(eye: eye, reach: SdfMeshShadowCascades.ReachOf(frame: frame, index: SdfMeshShadowCascades.NearEntry));
            var chosen = -1;

            // A loop rather than FindIndex: a predicate over this view's cell would allocate a closure each view and frame.
            for (var at = 0; ((at < m_anchors.Count) && (chosen < 0)); at++) {
                if ((m_anchors[at].View >= 0) && (m_anchors[at].Cell == cell)) { chosen = at; }
            }

            if ((chosen < 0) && (previous[view] is var held and >= 0) && (held < m_anchors.Count) && (m_anchors[held].View < 0)) {
                chosen = held;
            }
            if (chosen < 0) {
                chosen = m_anchors.FindIndex(match: static anchor => (anchor.View < 0));
            }
            // The first anchor's pools are the tables' reservation; a later one is made only where the device's heaps admit
            // its entries' pools now, else the view reads the nearest anchor.
            if ((chosen < 0) && (m_anchors.Count < MaxAnchors) &&
                ((m_anchors.Count == 0) || m_gpu.Bindings.CanAdmit(owner: "SDF world shadows anchor", pools: AnchorPools, refusal: out _))) {
                m_anchors.Add(item: new Anchor(owner: this, index: m_anchors.Count));
                chosen = (m_anchors.Count - 1);
            }
            // A taken anchor whose layers are given back holds them again only where the account has room, beside the
            // first, which the world cannot shadow without.
            if ((chosen > 0) && !m_anchors[chosen].Holds && m_reservation.Room < AnchorBytes(frame: frame, view: view)) {
                chosen = -1;
            }
            if (chosen < 0) {
                var nearest = float.MaxValue;

                for (var at = 0; (at < m_anchors.Count); at++) {
                    if (m_anchors[at].View < 0) { continue; }

                    var distance = Vector3.DistanceSquared(value1: frame.ViewAt(m_anchors[at].View).Camera.Position, value2: eye);

                    if (distance < nearest) { (chosen, nearest) = (at, distance); }
                }
                m_viewAnchors[view] = chosen;
                continue;
            }
            if (m_anchors[chosen].View < 0) {
                m_anchors[chosen].View = view;
                m_anchors[chosen].Cell = cell;
            }
            m_anchors[chosen].LastUpload = m_uploads;
            m_viewAnchors[view] = chosen;
        }
        // An anchor no view has read for AnchorKeptUploads gives its layers back: the one place an unread anchor's memory
        // is decided, pressure or not.
        foreach (var anchor in m_anchors) {
            if ((anchor.View < 0) && ((m_uploads - anchor.LastUpload) > AnchorKeptUploads)) {
                anchor.Release();
            }
        }
    }
    // The bytes one anchor's layers take at a view's texels: three light pairs, with glass extinction where the program has
    // glass that shadows, and its colour plane where that glass casts colour; and the cover's pair at its own texels while
    // the frame carries a landing field.
    private static long AnchorBytes(SdfFrame frame, int view) {
        var texels = SdfMeshShadowCascades.TexelsFor(frame: frame, view: view).Texels;
        var cover = ((SdfMeshShadowCascades.CoverOf(frame: frame) is { } field) ? PairBytes(texels: field.Texels) : 0L);

        return ((3L * (PairBytes(texels: texels) + (frame.Program.HasGlassShadows ? OpticalBytes(texels: texels, color: frame.Program.HasColoredGlassShadows) : 0L))) + cover);
    }
    private static long PairBytes(int texels) => SdfResidencySelector.ShadowPairBytes(texels);
    private static long OpticalBytes(int texels, bool color) => SdfResidencySelector.ShadowOpticalBytes(texels, color);
    // The ladder holds a peak. These are the bytes actually made, including spares while they stand.
    private void Hold(long bytes) => m_bytes += bytes;
    // Gives back the spare pairs no redraw holds.
    private void ReleaseSpares() {
        foreach (var spare in m_spares) { RetirePair(pair: spare); }
        m_spares.Clear();
    }
    // The pairs redraws under way hold, lent from the spares.
    private int LentPairs() {
        var lent = 0;

        foreach (var entry in Entries()) {
            if (entry.Lends) { lent++; }
        }
        return lent;
    }
    // Lends a spare pair of layers at an entry's texels for a redraw, making one where the spares hold none and the account
    // has room; a spare of another size gives way to it. Null where the spares are all lent, or while a new pair's memory
    // is being made off the frame thread (TryCreatePair), and the redraw waits for an upload that finds it made.
    private Pair? Lend(int texels) {
        var at = -1;

        m_sparesUsedAt = m_uploads;

        for (var spare = 0; ((spare < m_spares.Count) && (at < 0)); spare++) {
            if (m_spares[spare].Texels == texels) { at = spare; }
        }

        if (at >= 0) {
            var pair = m_spares[at];

            m_spares.RemoveAt(index: at);
            return pair;
        }
        var lent = LentPairs();

        if (((m_spares.Count + lent) >= MaxSparePairs) && (m_spares.Count > 0)) {
            RetirePair(pair: m_spares[^1]);
            m_spares.RemoveAt(index: (m_spares.Count - 1));
        }
        if ((m_spares.Count + lent) >= MaxSparePairs) {
            return null;
        }

        return TryCreatePair(texels: texels, part: "shadow-spare");
    }
    // Takes back a pair an entry no longer holds: a lent pair whose redraw ended, or a pair a redraw replaced. The spares
    // and the pairs lent stay within MaxSparePairs: the next decision gives back what passes it (KeepSpares).
    private void Give(Pair pair) {
        m_spares.Add(item: pair);
        m_sparesUsedAt = m_uploads;
    }
    // Gives back every spare once no redraw has used one for SpareKeptUploads uploads, and otherwise the spares past
    // MaxSparePairs with the pairs redraws hold.
    private void KeepSpares() {
        if ((m_spares.Count > 0) && ((m_uploads - m_sparesUsedAt) > SpareKeptUploads)) {
            ReleaseSpares();
            return;
        }

        var lent = LentPairs();

        while ((m_spares.Count > 0) && ((m_spares.Count + lent) > MaxSparePairs)) {
            RetirePair(pair: m_spares[0]);
            m_spares.RemoveAt(index: 0);
        }
    }
    // A deferred block and a hard refusal both leave this upload without the new layers. CreatePair's
    // scope frees any partial pair. Count the miss and let the next upload try again.
    private Pair? TryCreatePair(int texels, string part) =>
        Counted(made: GpuMemoryProvisioning.TryDeferred(state: (Owner: this, Texels: texels, Part: part), create: static state => state.Owner.CreatePair(texels: state.Texels, part: state.Part)));
    private IGpuBuffer? TryCreateBuffer(GpuObjectName name, ulong sizeBytes) =>
        Counted(made: GpuMemoryProvisioning.TryDeferred(state: (Buffers: m_gpu.BufferFactory, Name: name, Bytes: sizeBytes), create: static state => state.Buffers.CreateDeviceLocal(name: state.Name, sizeBytes: state.Bytes, usage: GpuBufferUsage.Storage)));
    private T? Counted<T>(T? made) where T : class {
        if (made is null) { m_memoryWaits++; }
        return made;
    }
    private Pair CreatePair(int texels, string part) {
        using var scope = new GpuCreationScope();
        var depth = scope.Own(created: CreateLayer(texels: texels, part: part, detail: "depth"));
        var exit = scope.Own(created: CreateLayer(texels: texels, part: part, detail: "exit"));
        var blocks = scope.Own(created: m_gpu.BufferFactory.CreateDeviceLocal(
            name: Name(part: part, detail: "blocks"),
            sizeBytes: SdfWorldPackage.ShadowBlockBytes(side: (uint)texels),
            usage: GpuBufferUsage.Storage));
        var pair = new Pair(blocks: blocks, depth: depth, exit: exit);

        scope.Complete();
        Hold(bytes: pair.Bytes);

        return pair;
    }
    private Layer CreateLayer(int texels, string part, string detail) {
        var image = m_gpu.ImageFactory.CreateDepth(
            attachment: SdfWorldPackage.MeshShadowDepthAttachment,
            height: (uint)texels,
            name: Name(part: part, detail: detail),
            sampled: true,
            width: (uint)texels);

        return new Layer(
            image: image,
            clear: m_gpu.RenderPassFactory.CreateFramebuffer(colors: [], depth: image, renderPass: m_tables.ShadowRenderPass),
            load: m_gpu.RenderPassFactory.CreateFramebuffer(colors: [], depth: image, renderPass: m_loadPass));
    }
    private void RetirePair(Pair? pair) {
        if (pair is null) { return; }
        Hold(bytes: -pair.Bytes);
        Retire(replaced: pair);
    }
    /// <summary>Records the decided work into the upload's command buffer, every image it writes left shader-readable for
    /// the views' submissions that follow.</summary>
    /// <param name="frame">The frame the tables hold.</param>
    /// <param name="commandBuffer">The upload's command buffer.</param>
    /// <param name="slot">The upload's ring slot.</param>
    internal void Record(SdfFrame frame, nint commandBuffer, int slot) {
        // One upload a frame: a freeze an earlier upload left without a frame start between ends here.
        if (m_frozen) {
            m_frozen = false;
            m_decided = false;
        }
        Decide(frame: frame);
        m_drew[slot] = AnyDraws();
        foreach (var entry in Entries()) {
            entry.Record(commandBuffer: commandBuffer, frame: frame, slot: slot);
        }
        RecordShelter(frame: frame, commandBuffer: commandBuffer, slot: slot);
    }
    // The listener's shelter (SdfListenerShelter): per ring slot what the upload copied of a cover layer about the
    // listener and the reading it publishes once the slot is known complete; and the copies made.
    private readonly ShelterSlot[] m_shelterSlots;
    private long m_shelterCopies;

    // Copies the window of the cover layer about the frame's listener into the slot's readback, through the camera the
    // layer is read through after this upload: the cover entry of the first anchor a view reads whose layer holds the
    // listener. A frame with a shelter to publish and no such layer publishes open when the slot completes, so readings
    // arrive in the order their uploads complete.
    private void RecordShelter(SdfFrame frame, nint commandBuffer, int slot) {
        var shelter = m_shelterSlots[slot];

        shelter.Sink = frame.Shelter;
        shelter.Copied = false;
        if ((frame.Shelter is null) || (frame.Listener is not { } listener)) { return; }
        foreach (var anchor in m_anchors) {
            if (anchor.View < 0) { continue; }
            var cover = anchor.EntryAt(index: SdfMeshShadowCascades.CoverEntry);

            if (cover.RecordWindow(commandBuffer: commandBuffer, slot: slot, point: listener, radius: SdfListenerShelter.Radius, shelter: shelter)) {
                shelter.Listener = listener;
                shelter.Copied = true;
                m_shelterCopies++;
                return;
            }
        }
    }
    // Publishes the reading the slot's upload copied: the share of the window's texels within the disc about the listener
    // whose caster stands in front of the listener along the cover's forward axis by more than ShelterBias.
    private static void PublishShelter(ShelterSlot shelter) {
        if (shelter.Sink is not { } sink) { return; }
        shelter.Sink = null;
        if (!shelter.Copied || (shelter.Readback is not { } readback)) {
            sink.Publish(sheltered: 0f);
            return;
        }

        const int Edge = SdfKernelInterfaces.ShadowWindowEdge;
        Span<float> depths = stackalloc float[Edge * Edge];

        readback.Read(destination: System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: depths));

        var camera = shelter.Camera;
        var texel = ((2f * camera.HalfHeight) / Math.Max(val1: shelter.Texels, val2: 1));
        var relative = (shelter.Listener - camera.Position);
        var receiver = Vector3.Dot(relative, camera.Forward);
        var centre = new Vector2(
            x: ((((Vector3.Dot(relative, camera.Right) / camera.HalfHeight) * 0.5f) + 0.5f) * shelter.Texels),
            y: ((0.5f - ((Vector3.Dot(relative, camera.Up) / camera.HalfHeight) * 0.5f)) * shelter.Texels));
        var radius = (SdfListenerShelter.Radius / texel);
        var covered = 0;
        var weighed = 0;

        for (var row = 0; (row < Edge); row++) {
            for (var column = 0; (column < Edge); column++) {
                var depth = depths[((row * Edge) + column)];
                var at = new Vector2(x: (shelter.FirstX + (column * shelter.Stride) + 0.5f), y: (shelter.FirstY + (row * shelter.Stride) + 0.5f));

                if ((depth < 0f) || (Vector2.DistanceSquared(value1: at, value2: centre) > (radius * radius))) { continue; }
                weighed++;
                // The layer holds reversed, linear depth over the camera's interval (passes/sdf-mesh-shadow.vert.hlsl).
                if ((camera.Far - (depth * (camera.Far - camera.Near))) < (receiver - ShelterBias)) { covered++; }
            }
        }
        sink.Publish(sheltered: ((weighed > 0) ? (covered / (float)weighed) : 0f));
    }

    // What one ring slot's upload copied for the listener's shelter (RecordShelter), which its completion publishes: the
    // reading it publishes into, whether it copied a window and through what (the camera, the layer's texels, the window's
    // first texel and stride, the listener), and the buffers the copy lands in, made on the first copy.
    private sealed class ShelterSlot {
        public SdfListenerShelter? Sink;
        public bool Copied;
        public SdfMeshShadowCamera Camera;
        public int Texels;
        public int FirstX;
        public int FirstY;
        public int Stride;
        public Vector3 Listener;
        public IGpuBuffer? Words;
        public IGpuReadbackBuffer? Readback;
    }

    // Every entry the world holds: the distant entry, then each anchor's. The walk is a struct, so the per-frame loops over
    // it allocate nothing.
    private EntryWalk Entries() => new(anchors: m_anchors, distant: m_distant);
    private struct EntryWalk(List<Anchor> anchors, Entry distant) {
        // The anchor being walked, -1 before the distant entry; the next entry of that anchor.
        private int m_anchor = -1;
        private int m_entry;

        public Entry Current { get; private set; } = null!;

        public readonly EntryWalk GetEnumerator() => this;
        public bool MoveNext() {
            if (m_anchor < 0) {
                m_anchor = 0;
                Current = distant;
                return true;
            }
            for (; (m_anchor < anchors.Count); m_anchor++, m_entry = 0) {
                var entries = anchors[m_anchor].Entries;

                if (m_entry < entries.Length) {
                    Current = entries[m_entry++];
                    return true;
                }
            }
            return false;
        }
    }
    // Whether any entry draws in the decided upload.
    private bool AnyDraws() {
        foreach (var entry in Entries()) {
            if (entry.Draws) { return true; }
        }
        return false;
    }
    // The GPU time the upload's shadow work took in the uploads whose shadows drew (each ring slot's, m_drew), as the
    // tables' upload timing measured its shadow part (Measured); the total, the count and the most of those measured.
    private readonly bool[] m_drew;
    private SampleSummary m_gpuAll = SampleSummaryMonoid.Empty;
    // The last RecentSamples measured uploads, so the report tells a world's steady cost from its arrival.
    private const int RecentSamples = 600;
    private readonly SlidingAggregate<SampleSummaryMonoid, double, SampleSummary> m_gpuRecent = new(capacity: RecentSamples);
    /// <summary>Commits the decided work once the upload that records it is submitted: the cameras and revisions each
    /// entry drew, the rectangles it drew, the layers a completed redraw replaced, and the next share of a redraw in
    /// progress.</summary>
    /// <param name="slot">The upload's ring slot.</param>
    internal void Submitted(int slot) {
        foreach (var entry in Entries()) {
            entry.Submitted(slot: slot);
        }
        m_uploads++;
        m_frozen = true;
    }
    /// <summary>Starts a frame of the residency: the next reader decides the work of the next upload.</summary>
    internal void BeginFrame() {
        m_frozen = false;
        m_decided = false;
    }
    /// <summary>Lets the selections read what an earlier upload into a ring slot read back, once the upload before the
    /// one about to reuse the slot is known complete.</summary>
    /// <param name="slot">The ring slot about to be reused.</param>
    internal void Completed(int slot) {
        foreach (var entry in Entries()) {
            entry.Completed(slot: slot);
        }
        PublishShelter(shelter: m_shelterSlots[slot]);
    }
    /// <summary>Takes the GPU time the shadow part of a completed upload took, as the tables' upload timing measured it,
    /// and counts it when that upload's shadows drew.</summary>
    /// <param name="slot">The completed upload's ring slot.</param>
    /// <param name="milliseconds">The shadow part's GPU time, in milliseconds.</param>
    /// <param name="kinds">That time by the kind of step it went to (<see cref="StepSelect"/> and its fellows), and
    /// last what no step named: <see cref="StepKinds"/> + 1 values, in milliseconds.</param>
    internal void Measured(int slot, double milliseconds, ReadOnlySpan<double> kinds) {
        if (!m_drew[slot]) { return; }
        m_gpuAll = SampleSummaryMonoid.Combine(left: m_gpuAll, right: SampleSummaryMonoid.Unit(value: milliseconds));
        m_gpuRecent.Push(value: milliseconds);
        for (var kind = 0; (kind < m_gpuKinds.Length); kind++) { m_gpuKinds[kind] += kinds[kind]; }
        m_drew[slot] = false;
    }
    /// <summary>The kinds of step the shadows' GPU time is read by (<see cref="SdfWorldTables.StampShadowStep"/>): a
    /// drawing's selection of its casters, its depth layer's raster, its exit layer's raster, the reduction of a layer's
    /// block bounds, and the optical layer's passes.</summary>
    internal const int StepSelect = 0;
    /// <summary>The depth layer's raster (<see cref="StepSelect"/>).</summary>
    internal const int StepDepth = 1;
    /// <summary>The exit layer's raster (<see cref="StepSelect"/>).</summary>
    internal const int StepExit = 2;
    /// <summary>The block bounds' reduction (<see cref="StepSelect"/>).</summary>
    internal const int StepBlocks = 3;
    /// <summary>The optical layer's passes (<see cref="StepSelect"/>).</summary>
    internal const int StepOptical = 4;
    /// <summary>The count of step kinds.</summary>
    internal const int StepKinds = 5;

    // The measured uploads' GPU time by step kind, and last what no step named, in milliseconds summed (Measured).
    private readonly double[] m_gpuKinds = new double[(StepKinds + 1)];

    // The mean GPU time a measured upload spent in each kind of step, for the report.
    private string DescribeSteps() {
        var count = Math.Max(val1: 1L, val2: m_gpuAll.Count);

        return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"select:{(m_gpuKinds[StepSelect] / count):0.000},depth:{(m_gpuKinds[StepDepth] / count):0.000},exit:{(m_gpuKinds[StepExit] / count):0.000},blocks:{(m_gpuKinds[StepBlocks] / count):0.000},optical:{(m_gpuKinds[StepOptical] / count):0.000},rest:{(m_gpuKinds[StepKinds] / count):0.000}");
    }
    /// <summary>Describes the world's shadows for <c>world.residency</c>: the uploads, the measured GPU time of their shadow
    /// work, what moved and what of it the entries judged, the bytes held, the spare pairs and the layers that waited for
    /// memory during provisioning or after refusal (<c>memory-waits</c>), the anchors and the views each serves, and each
    /// entry's camera, texels, holds, redraw, owed rectangles, measured triangles and whether it waits for memory.</summary>
    /// <returns>The description.</returns>
    public string Describe() => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
        handler: $"uploads={m_uploads} gpu={m_gpuAll.Mean:0.000}ms/{m_gpuAll.Count}timed/most{Most(summary: m_gpuAll):0.000}ms gpu-steps=[{DescribeSteps()}]ms recent={m_gpuRecent.Aggregate.Mean:0.000}ms/most{Most(summary: m_gpuRecent.Aggregate):0.000}ms moved={m_movedChanges}changes/{m_movedJudged}judged/{m_movedUnbounded}unbounded static={m_casterChanges}changes/{m_casterUnbounded}unbounded casters={((m_casterAudience == 0) ? "own" : "neutral")}/{m_castersChanged}changes finest={m_finestTexel * 1000f:0.#}mm bytes={m_bytes} layer-rung={m_layerRung} layer-peak={m_reservation.Peak} spares={m_spares.Count}/{LentPairs()}lent memory-waits={m_memoryWaits} unseen-releases={m_unseenReleases} shelter-copies={m_shelterCopies} anchors={m_anchors.Count(predicate: static anchor => (anchor.View >= 0))}/{m_anchors.Count} views={string.Join(separator: ',', values: m_viewAnchors.AsSpan(0, m_viewCount).ToArray())} {m_distant.Describe()} {string.Join(separator: ' ', values: m_anchors.SelectMany(selector: static anchor => anchor.Entries).Select(selector: static entry => entry.Describe()))}");

    private static double Most(SampleSummary summary) => ((summary.Count > 0L) ? summary.Maximum : 0d);

    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        foreach (var entry in Entries()) { entry.Dispose(); }
        foreach (var spare in m_spares) { RetirePair(pair: spare); }
        m_spares.Clear();
        foreach (var shelter in m_shelterSlots) {
            shelter.Words?.Dispose();
            shelter.Readback?.Dispose();
        }
        m_loadPass.Dispose();
        m_counters.Dispose();
        m_reservation.Dispose();
    }

    private GpuObjectName Name(string part, string? detail = null, int index = 0) => new(detail: detail, index: index, owner: $"{m_tables.DebugLabel} shadows", part: part);
    // The image, framebuffer or buffer a reallocation replaced, retired behind every submission that may still read it.
    private void Retire(IDisposable? replaced) {
        if (replaced is null) { return; }
        m_tables.RetireShadowObject(replaced: replaced);
    }

    // One place the world's views look at: its near, far, secondary and cover entries, the view it is centred on this
    // upload (-1 while none reads it), that view's near cell and fit, and the upload a view last read it.
    private sealed class Anchor(SdfWorldShadows owner, int index) {
        public Entry[] Entries { get; } = [
            new(index: SdfMeshShadowCascades.NearEntry, owner: owner, ring: SdfWorldTables.FrameRingSize, anchor: index),
            new(index: SdfMeshShadowCascades.FarEntry, owner: owner, ring: SdfWorldTables.FrameRingSize, anchor: index),
            new(index: SdfMeshShadowCascades.SecondEntry, owner: owner, ring: SdfWorldTables.FrameRingSize, anchor: index),
            new(index: SdfMeshShadowCascades.CoverEntry, owner: owner, ring: SdfWorldTables.FrameRingSize, anchor: index),
        ];
        // The entry of an index the anchor holds: every entry but the distant map, which the world holds once.
        public Entry EntryAt(int index) => ((index == SdfMeshShadowCascades.CoverEntry) ? Entries[(AnchorEntries - 1)] : Entries[index]);
        public int Index { get; } = index;
        public int View { get; set; } = -1;
        public Vector3 Cell { get; set; }
        public SdfMeshShadowCascades Fit;
        public ulong LastUpload { get; set; }
        // Whether any entry holds its layers.
        public bool Holds {
            get {
                foreach (var entry in Entries) {
                    if (entry.Allocated) { return true; }
                }
                return false;
            }
        }

        // Gives the layers back; the next view that takes the anchor allocates them again.
        public void Release() {
            foreach (var entry in Entries) { entry.ReleaseLayers(); }
        }
    }

    // One image an entry draws into, the framebuffers that clear and load it, and the layout the upload last left it in.
    private sealed class Layer(IGpuImage image, IGpuFramebuffer clear, IGpuFramebuffer load) : IDisposable {
        public IGpuImage Image { get; } = image;
        public IGpuFramebuffer Clear { get; } = clear;
        public IGpuFramebuffer Load { get; } = load;
        public GpuImageLayout Layout { get; set; } = GpuImageLayout.Undefined;
        public void Dispose() {
            Clear.Dispose();
            Load.Dispose();
            Image.Dispose();
        }
    }

    // An entry's depth and exit layers, which a redraw draws together and readers bind together, and their block bounds
    // (SdfWorldPackage.MeshShadowNearBlocks), which the surface pass classifies receivers by.
    //
    // Invariant: whenever a view may read the pair, its block bounds describe its layers, or say nothing. One place
    // keeps it, the entry's recording (Entry.Record, through Entry.Reduce): the bounds are zeroed before anything else
    // touches a new pair, so no record says anything; the upload that completes a whole redraw into the pair reduces
    // every block after its last drawing; and an upload that redraws a rectangle of a standing pair, or its glass
    // extinction, reduces the blocks that drawing can change before the layers rest. A redraw spread over several
    // uploads draws into a borrowed pair no view binds (ReadPair), whose bounds are never read meanwhile, or, for an
    // entry that does not stand, over the entry's own pair, whose bounds each share before the last zeroes first.
    private sealed class Pair(Layer depth, Layer exit, IGpuBuffer blocks) : IDisposable {
        public Layer Depth { get; } = depth;
        public Layer Exit { get; } = exit;
        public IGpuBuffer Blocks { get; } = blocks;
        // Whether the bounds are zeroed or reduced. False for a new buffer, which holds whatever its memory held, and for
        // a pair whose layers a redraw is part way through drawing in place; the upload that finds it false zeroes them.
        public bool BlocksZeroed { get; set; }
        public int Texels => (int)Depth.Image.Width;
        public long Bytes => PairBytes(texels: Texels);
        public void Dispose() {
            Blocks.Dispose();
            Depth.Dispose();
            Exit.Dispose();
        }
    }

    // A rectangle of an entry's texels, X0 and Y0 inclusive, X1 and Y1 exclusive, rows counted down from the top.
    private readonly record struct TexelRect(int X0, int Y0, int X1, int Y1) {
        public long Area => ((long)(X1 - X0) * (Y1 - Y0));
        public bool IsEmpty => ((X1 <= X0) || (Y1 <= Y0));
        public TexelRect Union(in TexelRect other) => new(X0: Math.Min(X0, other.X0), Y0: Math.Min(Y0, other.Y0), X1: Math.Max(X1, other.X1), Y1: Math.Max(Y1, other.Y1));
        public bool Touches(in TexelRect other) => ((X0 <= other.X1) && (other.X0 <= X1) && (Y0 <= other.Y1) && (other.Y0 <= Y1));
    }

    // The rectangles of a layer owed a redraw, at most MaxRectangles and never overlapping, or the whole layer.
    private sealed class OwedRects {
        private readonly TexelRect[] m_rects = new TexelRect[MaxRectangles];

        public int Count { get; private set; }
        public bool All { get; private set; }
        public TexelRect this[int index] => m_rects[index];
        public long Area {
            get {
                var area = 0L;

                for (var at = 0; (at < Count); at++) { area += m_rects[at].Area; }
                return area;
            }
        }
        public bool IsEmpty => (!All && (Count == 0));

        public void Clear() {
            Count = 0;
            All = false;
        }
        // Takes the rectangle at an index out of the owed ones.
        public TexelRect TakeAt(int index) {
            var rect = m_rects[index];

            m_rects[index] = m_rects[--Count];
            return rect;
        }
        // Owes one rectangle of a layer of `texels` a side.
        public void Add(TexelRect rect, int texels) => Owe(rect: rect, texels: texels);
        public void OweAll() {
            Count = 0;
            All = true;
        }
        // Owes a footprint's rectangle in a layer of `texels` a side.
        public bool Owe(in Footprint footprint, int texels) {
            if (All) { return true; }
            var rect = new TexelRect(
                X0: Math.Clamp(value: ((int)MathF.Floor(footprint.U - footprint.HalfU) - RectanglePad), min: 0, max: texels),
                Y0: Math.Clamp(value: ((int)MathF.Floor(footprint.V - footprint.HalfV) - RectanglePad), min: 0, max: texels),
                X1: Math.Clamp(value: ((int)MathF.Ceiling(footprint.U + footprint.HalfU) + RectanglePad), min: 0, max: texels),
                Y1: Math.Clamp(value: ((int)MathF.Ceiling(footprint.V + footprint.HalfV) + RectanglePad), min: 0, max: texels)
            );
            Owe(rect, texels);
            return !rect.IsEmpty;
        }
        // Takes every rectangle another owes, in a layer of `texels` a side.
        public void Merge(OwedRects other, int texels) {
            if (other.All) {
                OweAll();
                return;
            }
            for (var at = 0; (at < other.Count); at++) { Owe(rect: other.m_rects[at], texels: texels); }
        }
        // Merges a rectangle into the owed ones: into one it touches, else a new one, else the one whose union grows least;
        // a grown union then absorbs every other it touches, so no two owed rectangles overlap. Each rectangle selects and
        // draws every caster in its box, so past half the layer one whole redraw costs less.
        private void Owe(TexelRect rect, int texels) {
            if (All || rect.IsEmpty) { return; }

            var into = -1;

            for (var at = 0; ((at < Count) && (into < 0)); at++) {
                if (m_rects[at].Touches(other: in rect)) { into = at; }
            }
            if ((into < 0) && (Count < MaxRectangles)) {
                m_rects[Count++] = rect;
            } else {
                if (into < 0) {
                    var growth = long.MaxValue;

                    for (var at = 0; (at < Count); at++) {
                        var grown = (m_rects[at].Union(other: in rect).Area - m_rects[at].Area);

                        if (grown < growth) { (into, growth) = (at, grown); }
                    }
                }
                m_rects[into] = m_rects[into].Union(other: in rect);
                for (var at = 0; (at < Count);) {
                    if ((at == into) || !m_rects[at].Touches(other: in m_rects[into])) {
                        at++;
                        continue;
                    }
                    m_rects[into] = m_rects[into].Union(other: in m_rects[at]);
                    m_rects[at] = m_rects[--Count];
                    if (into == Count) { into = at; }
                    at = 0;
                }
            }
            if ((2L * Area) >= ((long)texels * texels)) { OweAll(); }
        }
    }

    // Where a caster lies in an entry's texels: the centre across the plane and along the light, the half extents across
    // the plane.
    private readonly record struct Footprint(float U, float V, float W, float HalfU, float HalfV) {
        // Where a box lies in a camera's texels, `texels` a side: its centre and half extents across the plane, and its
        // centre's depth along the light, in texels.
        public static Footprint Of(in SdfMeshBox box, in SdfMeshShadowCamera camera, int texels) {
            var relative = (box.Center - camera.Position);
            var scale = ((0.5f * texels) / camera.HalfHeight);

            return new Footprint(
                U: ((((Vector3.Dot(relative, camera.Right) / camera.HalfHeight) * 0.5f) + 0.5f) * texels),
                V: ((0.5f - ((Vector3.Dot(relative, camera.Up) / camera.HalfHeight) * 0.5f)) * texels),
                W: (Vector3.Dot(relative, camera.Forward) * scale),
                HalfU: (((MathF.Abs(Vector3.Dot(box.HalfX, camera.Right)) + MathF.Abs(Vector3.Dot(box.HalfY, camera.Right))) + MathF.Abs(Vector3.Dot(box.HalfZ, camera.Right))) * scale),
                HalfV: (((MathF.Abs(Vector3.Dot(box.HalfX, camera.Up)) + MathF.Abs(Vector3.Dot(box.HalfY, camera.Up))) + MathF.Abs(Vector3.Dot(box.HalfZ, camera.Up))) * scale));
        }
        // Whether another footprint of the same caster lies MoveTexels or more away, across the plane, in extent or along
        // the light.
        public bool Movable(in Footprint other) =>
            ((MathF.Abs(U - other.U) + MathF.Abs(HalfU - other.HalfU)) >= MoveTexels) ||
            ((MathF.Abs(V - other.V) + MathF.Abs(HalfV - other.HalfV)) >= MoveTexels) ||
            (MathF.Abs(W - other.W) >= MoveTexels);
    }

    // What an entry draws for one upload.
    private struct Work {
        // The share of a redraw drawn, -1 for none; the shares the redraw takes; whether this share completes it; the
        // pair it draws into (null for the entry's own) and the tag its measurement carries.
        public int Share;
        public int Slices;
        public bool Completes;
        public SdfMeshShadowCamera Camera;
        public Vector3 Cell;
        public Pair? Target;
        public long Tag;
        // The rectangles drawn again this upload, taken from the entry's owed rectangles when decided.
        public int Rectangles;
        // Whether the glass extinction is drawn again over the whole layer.
        public bool Optical;
        // The rate counters the frame counts into, which the upload's submission counts the work into.
        public WorkCounterSet? Counts;
    }

    // A redraw of an entry's layers: the camera, cell and texels it draws from, its shares, the share it draws next, the
    // pair lent to it (null while it draws into the entry's own layers, which no reader reads), and its serial, which its
    // shares' measurements carry. Until its first share is submitted it follows the entry's fit.
    private readonly record struct Redraw(SdfMeshShadowCamera Camera, Vector3 Cell, int Slices, int Next, int Texels, Pair? Target, long Serial) {
        public bool Started => (Next > 0);
    }

    // One entry of the cascade set: its layers, its selections and their sets per ring slot, and what it holds.
    private sealed class Entry : IDisposable {
        private readonly SdfWorldShadows m_owner;
        private readonly nint m_pool;
        private readonly SdfMeshOcclusion[] m_selections;
        private readonly SdfMeshOcclusion.Storage m_selectionStorage;
        private readonly IGpuStorageBuffer[][] m_blocks;
        private readonly nint[][] m_meshSets;
        private readonly IGpuBuffer?[][][] m_meshSetBuffers;
        private readonly IGpuBuffer?[][][] m_meshSetOcclusion;
        private readonly nint[][] m_meshSetTargets;
        private readonly nint[][] m_occlusionSets;
        private readonly IGpuBuffer?[][] m_occlusionSetBuffers;
        private readonly nint[] m_occlusionSetTargets;
        private readonly nint[] m_glassSets;
        private readonly IGpuBuffer?[][] m_glassSetBuffers;
        private readonly IGpuBuffer?[][] m_glassSetOcclusion;
        private readonly nint[] m_glassSetTargets;
        // The block reduction's set a ring slot (Reduce), written again by each upload that reduces.
        private readonly nint[] m_blockSets;
        // The shadow window's set a ring slot (RecordWindow), the cover entry's alone; empty for any other entry.
        private readonly nint[] m_windowSets;
        private long m_blockReductions;
        private long m_blocksReduced;
        private readonly SdfShadowEntryCounts m_kinds;
        // The rectangles this entry owes in the texels of the camera receivers read; those this upload's work took from
        // them when decided, returned to them if the upload is decided again unsubmitted; and those a redraw under way
        // owes its own layers for what moved while it drew, which become the owed rectangles when it lands.
        private readonly OwedRects m_owed = new();
        private readonly OwedRects m_taken = new();
        private readonly OwedRects m_pending = new();
        private bool m_owedOptical;
        private bool m_takenOptical;
        // Where the entry last drew each staged row's caster (Note), by StampedIndexTable.IndexOfSigned of its key: every
        // whole redraw clears it, after which a row's next change says where the redraw drew it.
        private readonly StampedIndexTable<Footprint> m_drawn = new();

        private Pair? m_front;
        // Whether this upload's layers or extinction buffer wait for their memory to be made off the frame thread
        // (Allocate): an entry with no layers yet holds nothing until they are made, one replacing its layers keeps
        // reading the standing ones, and either reads as not standing meanwhile.
        private bool m_waits;
        private bool m_opticalInitialized;
        // The side the glass extinction buffer was sized for; zero while none is held.
        private int m_opticalTexels;
        // Whether the glass extinction buffer holds the colour plane.
        private bool m_opticalColor;
        private int m_texels;
        // The pair readers bound after the last decision, whose replacement moves the views' binding revision.
        private Pair? m_bound;

        // What the last submitted upload committed: the camera, cell and texels the layers were drawn at and whether they
        // stand.
        private SdfMeshShadowCamera m_camera;
        private Vector3 m_cell;
        private bool m_stands;
        private Redraw? m_redraw;
        private int m_heldUploads;
        // This upload's work, decided and then recorded; whether the scheduler admitted a share and whether the recording
        // drew the work, which Submitted commits.
        private Work m_work;
        private bool m_admitted;
        private bool m_recorded;
        private bool m_holds;
        private int m_rank;
        // The vertices this entry's last whole redraw measured (zero while none is), and the measurements of the redraw
        // being measured: its serial, the vertices its shares measured and how many; and the vertices its rectangles drew.
        private long m_wholeVertices;
        private long m_measuringSerial = -1;
        private long m_measuringVertices;
        private int m_measuringShares;
        private long m_lastWholeVertices;
        private long m_rectVertices;
        private long m_rectArea;
        private long m_rectDrawings;
        private int m_slicesDrawn;
        // What ended the standing layers' holds: the light's turn, the eye's cell, a static caster, the fit's extent.
        private long m_endedByTurn;
        private long m_endedByCell;
        private long m_endedByStatic;
        private long m_endedByFit;
        private long m_endedByMotion;

        public Entry(int index, SdfWorldShadows owner, int ring, int anchor) {
            Index = index;
            m_owner = owner;
            FollowsMotion = (index != SdfMeshShadowCascades.DistantEntry);
            m_kinds = SdfUpdateRateCounts.ShadowEntries[index];
            Part = (FollowsMotion ? $"shadow-{EntryNames[index]}.a{anchor}" : $"shadow-{EntryNames[index]}");

            var gpu = owner.m_gpu;
            var tables = owner.m_tables;
            var named = $"{tables.DebugLabel} shadows";

            // The distant entry and the first anchor's take the pools the tables reserved at construction; a later anchor's
            // entries were admitted before it was made (Assign).
            m_pool = tables.TakeShadowPool();
            if (m_pool == 0) {
                m_pool = gpu.Bindings.CreatePool(name: owner.Name(part: Part, detail: "descriptors"), sizes: EntryPoolSizes);
            }

            // Every drawing of the entry selects into one storage: an upload records them one after another, each staging,
            // selecting and drawing before the next stages, and they share the entry's texels.
            m_selectionStorage = new SdfMeshOcclusion.Storage(buffers: gpu.BufferFactory, owner: named, part: $"{Part} selections", slots: ring);
            m_selections = new SdfMeshOcclusion[Kinds];
            // The shadows belong to the residency, not to an instance a withdrawal resets, so their readbacks share one
            // generation that never advances.
            var generation = new RenderGraphGeneration();

            for (var kind = 0; (kind < Kinds); kind++) {
                m_selections[kind] = new SdfMeshOcclusion(buffers: gpu.BufferFactory, owner: named, slots: ring, cascade: true, generation: generation, optical: (kind == OpticalKind), measures: true,
                    part: kind switch { WholeKind => Part, OpticalKind => $"{Part} glass", _ => $"{Part} rect{kind - FirstRectangleKind}" }, storage: m_selectionStorage);
            }
            m_selections[WholeKind].Measured = MeasuredWhole;
            for (var kind = FirstRectangleKind; (kind < Kinds); kind++) {
                m_selections[kind].Measured = MeasuredRectangle;
            }
            m_blocks = new IGpuStorageBuffer[Kinds][];
            m_meshSets = new nint[Kinds][];
            m_meshSetBuffers = new IGpuBuffer?[Kinds][][];
            m_meshSetOcclusion = new IGpuBuffer?[Kinds][][];
            m_meshSetTargets = new nint[Kinds][];
            m_occlusionSets = new nint[Kinds * ring * OcclusionSets][];
            m_occlusionSetBuffers = new IGpuBuffer?[Kinds * ring * OcclusionSets][];
            m_occlusionSetTargets = new nint[Kinds * ring * OcclusionSets];
            m_glassSets = new nint[ring];
            m_glassSetBuffers = new IGpuBuffer?[ring][];
            m_glassSetOcclusion = new IGpuBuffer?[ring][];
            m_glassSetTargets = new nint[ring];

            var meshLayout = tables.MeshPipeline.GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)];
            var occlusionLayout = tables.OcclusionPipeline.GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)];
            var reductionLayout = tables.Pipeline(kernel: SdfKernel.ShadowBlocks).GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)];
            var blockBytes = (ulong)IGpuBindings.ConstantBufferBytes(blockBytes: (uint)SdfFrameBlock.SizeBytes);

            m_blockSets = new nint[ring];
            for (var slot = 0; (slot < ring); slot++) {
                m_blockSets[slot] = gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: reductionLayout, name: owner.Name(part: Part, detail: "blocks group", index: slot), poolHandle: m_pool);
            }
            // Only the cover's layer is read back about a point (RecordWindow).
            m_windowSets = new nint[(index == SdfMeshShadowCascades.CoverEntry) ? ring : 0];
            if (m_windowSets.Length > 0) {
                var windowLayout = tables.Pipeline(kernel: SdfKernel.ShadowWindow).GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)];

                for (var slot = 0; (slot < ring); slot++) {
                    m_windowSets[slot] = gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: windowLayout, name: owner.Name(part: Part, detail: "window group", index: slot), poolHandle: m_pool);
                }
            }

            for (var kind = 0; (kind < Kinds); kind++) {
                m_blocks[kind] = new IGpuStorageBuffer[ring];
                m_meshSets[kind] = new nint[ring];
                m_meshSetBuffers[kind] = new IGpuBuffer?[ring][];
                m_meshSetOcclusion[kind] = new IGpuBuffer?[ring][];
                m_meshSetTargets[kind] = new nint[ring];
                for (var slot = 0; (slot < ring); slot++) {
                    var block = gpu.BufferFactory.CreateHostVisible(name: owner.Name(part: Part, detail: $"pass block {kind}", index: slot), sizeBytes: blockBytes, usage: GpuBufferUsage.Uniform);

                    m_blocks[kind][slot] = block;
                    m_meshSets[kind][slot] = gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: meshLayout, name: owner.Name(part: Part, detail: $"mesh group {kind}", index: slot), poolHandle: m_pool);
                    gpu.Bindings.WriteConstantBuffer(arrayElement: 0, binding: 0, bufferHandle: block.BufferHandle, bufferSize: block.SizeBytes, descriptorSetHandle: m_meshSets[kind][slot]);
                    m_meshSetBuffers[kind][slot] = new IGpuBuffer?[SdfWorldTables.MeshSetBuffers];
                    m_meshSetOcclusion[kind][slot] = new IGpuBuffer?[SdfWorldTables.MeshSetOcclusionBuffers];
                    for (var phase = 0; (phase < OcclusionSets); phase++) {
                        var at = OcclusionSetOf(kind: kind, slot: slot, phase: phase);

                        m_occlusionSets[at] = [gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: occlusionLayout, name: owner.Name(part: Part, detail: $"occlusion group {kind}.{phase}", index: slot), poolHandle: m_pool)];
                        gpu.Bindings.WriteConstantBuffer(arrayElement: 0, binding: 0, bufferHandle: block.BufferHandle, bufferSize: block.SizeBytes, descriptorSetHandle: m_occlusionSets[at][0]);
                        m_occlusionSetBuffers[at] = new IGpuBuffer?[SdfWorldTables.MeshSetBuffers + SdfWorldTables.MeshSetOcclusionBuffers];
                    }
                    if (kind == OpticalKind) {
                        m_glassSets[slot] = gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: meshLayout, name: owner.Name(part: Part, detail: "glass group", index: slot), poolHandle: m_pool);
                        gpu.Bindings.WriteConstantBuffer(arrayElement: 0, binding: 0, bufferHandle: block.BufferHandle, bufferSize: block.SizeBytes, descriptorSetHandle: m_glassSets[slot]);
                        m_glassSetBuffers[slot] = new IGpuBuffer?[SdfWorldTables.MeshSetBuffers];
                        m_glassSetOcclusion[slot] = new IGpuBuffer?[SdfWorldTables.MeshSetOcclusionBuffers];
                    }
                }
            }
        }

        public int Index { get; }
        // The name its layers and selections are created under.
        public string Part { get; }
        // Whether the entry draws every caster and follows what moves by rectangles (the near, far, secondary and cover
        // entries), rather than holding the static scene alone (the distant map).
        public bool FollowsMotion { get; }
        // Whether the entry holds what stops falling things rather than light (the cover entry): every glass draw is an
        // opaque caster in its depth, and it draws no extinction.
        private bool StopsFalling => (Index == SdfMeshShadowCascades.CoverEntry);
        public IGpuBuffer? Optical { get; private set; }
        // Whether the entry holds its layers.
        public bool Allocated => (m_front is not null);
        // The camera receivers read through after this upload: the one this upload completes a redraw from, else the
        // committed one, else none.
        public SdfMeshShadowCamera ReaderCamera => (Completes ? m_work.Camera : (m_stands ? m_camera : default));
        // A replacement the device deferred keeps its former layer. Never address that layer at the new side.
        public SdfMeshShadowCamera ReaderAt(int texels) => texels == m_texels ? ReaderCamera : default;
        private ulong m_lastRead;
        // The finest texel, in metres, a change is judged against: the layer receivers read after this upload, and a
        // redraw under way, which owes what moves while it draws; zero for neither.
        public float JudgedTexel {
            get {
                var standing = ((ReaderCamera.HalfHeight > 0f) ? ((2f * ReaderCamera.HalfHeight) / Math.Max(val1: m_texels, val2: 1)) : float.MaxValue);
                var drawing = ((m_redraw is { Started: true } redraw) ? ((2f * redraw.Camera.HalfHeight) / Math.Max(val1: redraw.Texels, val2: 1)) : float.MaxValue);
                var finest = MathF.Min(x: standing, y: drawing);

                return ((finest < float.MaxValue) ? finest : 0f);
            }
        }
        // Whether this upload's admitted share completes a redraw.
        private bool Completes => (m_admitted && m_work.Completes);
        // The pair receivers bind after this upload: the pair a redraw completing this upload drew into, else the entry's
        // own.
        private Pair? ReadPair => ((Completes && (m_work.Target is { } target)) ? target : m_front);

        // The layer receivers sample.
        public Layer? Read(bool exit) => ((ReadPair is { } pair) ? (exit ? pair.Exit : pair.Depth) : null);
        // The block bounds of the layers receivers sample.
        public IGpuBuffer? ReadBlocks => ReadPair?.Blocks;
        // Whether this upload's work draws anything.
        public bool Draws => (m_holds && (m_admitted || (m_work.Rectangles > 0) || m_work.Optical || (m_front?.Depth.Layout == GpuImageLayout.Undefined)));
        // Whether the entry wants a share of a redraw this upload.
        public bool Wants => (m_holds && (m_redraw is not null));
        // Whether a redraw under way holds a pair lent from the spares.
        public bool Lends => (m_redraw?.Target is not null);
        // The order the scheduler admits shares in: redraws under way first (they hold a lent pair), then entries no
        // reader has seen drawn, then by anchor, then the far entry, the near, the cover, the secondary and the distant map.
        public long Priority => ((((m_redraw is { Started: true }) || (m_redraw?.Target is not null)) ? 0L : (1L << 40)) |
            (m_stands ? (1L << 32) : 0L) | (((long)m_rank) << 8) | (long)(Index switch {
                SdfMeshShadowCascades.FarEntry => 0,
                SdfMeshShadowCascades.NearEntry => 1,
                SdfMeshShadowCascades.CoverEntry => 2,
                SdfMeshShadowCascades.SecondEntry => 3,
                _ => 4,
            }));
        // The vertices this upload's share of the wanted redraw is expected to draw: the entry's measured whole over its
        // shares, else another anchor's of the same entry, else the whole budget.
        public long ShareVertices => ((m_redraw is { } redraw) && (Estimate is var whole and > 0L)) ? ((whole + redraw.Slices - 1L) / redraw.Slices) : UploadVertices;
        // Whether the entry, where a view reads it, has drawn its layers and owes nothing a later upload would draw.
        public bool Stands => (!m_waits && (!m_holds || (m_stands && (m_redraw is null) && m_owed.IsEmpty && !m_owedOptical)));
        // The vertices a whole redraw of the entry is expected to draw: its own last measurement, else its index's.
        private long Estimate => ((m_wholeVertices > 0L) ? m_wholeVertices : m_owner.m_indexVertices[Index]);
        // The vertices a rectangle of the entry is expected to draw a texel: what its rectangles measured, else its whole
        // spread over the layer, else nothing known.
        private double RectangleDensity => ((m_rectArea > 0L)
            ? (m_rectVertices / (double)m_rectArea)
            : ((m_texels > 0) ? (Estimate / ((double)m_texels * m_texels)) : 0d));

        private static int OcclusionSetOf(int kind, int slot, int phase) => ((((kind * SdfWorldTables.FrameRingSize) + slot) * OcclusionSets) + phase);

        // Chooses the redraw this upload wants, before the scheduler admits a share of it: the one under way, else one of
        // the fresh fit while the layers no longer hold for it.
        public void Want(in SdfMeshShadowCascades fit, SdfFrame frame, Vector3 eye, int rank) {
            Restore();
            m_work = new Work { Share = -1, Counts = frame.RateCounts };
            m_admitted = false;
            m_recorded = false;
            m_rank = rank;
            m_waits = false;
            m_holds = fit.Holds(index: Index);
            if (!m_holds) {
                // A still-active anchor may lose just its fill light, cover or distant map. That layer follows
                // the same retirement grace as an unread anchor, including any pair a partial redraw held.
                EndRedraw();
                if (Allocated && m_owner.m_uploads - m_lastRead > AnchorKeptUploads) { ReleaseLayers(); }
                return;
            }
            m_lastRead = m_owner.m_uploads;

            var fresh = fit[Index];
            var texels = fit.TexelsOf(index: Index);
            var reach = SdfMeshShadowCascades.ReachOf(frame: frame, index: Index);
            var cell = SdfMeshShadowCascades.CellOf(eye: eye, reach: reach);
            var rates = frame.UpdateRates;
            var holds = ((rates & SdfUpdateRates.ShadowDistant) != 0);
            var tolerance = TurnRadiansOf(frame: frame, camera: in fresh, texels: texels, reach: reach, slope: fit.Entry(index: Index).Slope);
            var reallocated = Allocate(frame: frame, texels: texels);

            // When memory is unavailable, an entry with none yet holds nothing this upload, so views read the
            // filler and nothing draws; one whose texels changed keeps its standing layers, camera, owed rectangles and
            // any redraw under way, all at its old texels, until the new layers are made.
            if (m_front is null) {
                m_holds = false;
                return;
            }
            if (m_texels != texels) {
                return;
            }

            if ((m_redraw is { } running) && ((running.Texels != texels) || reallocated)) {
                EndRedraw();
            }
            if (m_redraw is { Started: true }) {
                return;
            }
            // The distant map's changed casters are drawn by a whole redraw spread over its shares, rather than by
            // rectangles one upload would draw at once, when those rectangles are expected to cost more than an upload's
            // rectangles may; it follows no motion, so its changes can wait the frames the shares take.
            if (!FollowsMotion && !m_owed.IsEmpty && !m_owed.All && ((RectangleDensity * m_owed.Area) > RectangleVertices)) {
                m_owed.OweAll();
            }

            var held = (
                holds &&
                m_stands &&
                (m_camera.HalfHeight == fresh.HalfHeight) &&
                (m_camera.Far == fresh.Far) &&
                (m_cell == cell) &&
                // The chord between unit directions is their angle to well under a part in a million at these turns.
                (Vector3.Distance(value1: m_camera.Forward, value2: fresh.Forward) <= tolerance) &&
                // A changed caster is drawn again by the rectangles its change owes (Note, OweCaster); a layer owed whole
                // is drawn again by a scheduled redraw, never by one rectangle in one upload.
                !m_owed.All
            );

            if (held) {
                EndRedraw();
                return;
            }
            // What ended a standing layer's hold, counted once a redraw for the report.
            if (m_stands && (m_redraw is null)) {
                if ((m_camera.HalfHeight != fresh.HalfHeight) || (m_camera.Far != fresh.Far)) { m_endedByFit++; }
                else if (m_cell != cell) { m_endedByCell++; }
                else if (m_owed.All && !FollowsMotion) { m_endedByStatic++; }
                else if (m_owed.All) { m_endedByMotion++; }
                else if (holds) { m_endedByTurn++; }
            }
            // A redraw not yet under way follows the fit, keeping a pair already lent to it.
            m_redraw = new Redraw(Camera: fresh, Cell: cell, Slices: SlicesOf(frame: frame, rates: rates), Next: 0, Texels: texels,
                Target: m_redraw?.Target, Serial: (m_redraw?.Serial ?? ++m_owner.m_redrawSerial));
        }
        // Admits this upload's share of the wanted redraw: one of a standing entry not yet under way borrows a spare pair,
        // and waits where none is free. Returns whether the share is admitted.
        public bool Admit() {
            if (m_redraw is not { } redraw) { return false; }
            // A redraw of one share lands in the upload that draws it, before any view of the frame reads the layers, so
            // it draws over the entry's own pair as a rectangle does; only one spread over several uploads borrows a pair
            // for readers to keep the standing layers meanwhile.
            if (m_stands && (redraw.Slices > 1) && (redraw.Target is null)) {
                if (m_owner.Lend(texels: redraw.Texels) is not { } lent) { return false; }
                m_redraw = redraw with { Target = lent };
            }
            m_admitted = true;

            return true;
        }
        // Completes this upload's work once the scheduler has admitted the shares: the share, the rectangles and the glass
        // extinction, and the pair readers bind; returns whether it changes what receivers read.
        public bool Finish(SdfFrame frame, ulong upload) {
            if (!m_holds) {
                Bind();
                return false;
            }
            if (m_admitted && (m_redraw is { } drawing)) {
                m_work.Share = drawing.Next;
                m_work.Slices = drawing.Slices;
                m_work.Completes = (drawing.Next == (drawing.Slices - 1));
                m_work.Camera = drawing.Camera;
                m_work.Cell = drawing.Cell;
                m_work.Target = drawing.Target;
                m_work.Tag = ((drawing.Serial << SliceBits) | (long)drawing.Slices);
            }

            var completes = Completes;
            var reallocated = (ReadPair != m_bound);

            // The far entry draws its moving casters at its authored rate, owing what moved between; every other entry takes
            // its owed rectangles on every upload, the distant map's being where static casters changed (OweCaster).
            var rates = frame.UpdateRates;
            var paced = (((rates & SdfUpdateRates.ShadowFar) == 0) || (Index != SdfMeshShadowCascades.FarEntry) || ((upload % (ulong)FarPeriodOf(frame: frame)) == 0UL));

            // A layer drawn anew answers every change its redraw saw; what changed while it drew is owed when it lands.
            // This upload takes the owed rectangles whose expected vertices fit RectangleVertices, at least one, and the
            // rest wait; a layer owed whole waits for the scheduled redraw that owing it wants.
            if ((ReaderCamera.HalfHeight > 0f) && paced && !completes && !m_owed.All) {
                var density = RectangleDensity;
                var spent = 0d;

                for (var at = 0; (at < m_owed.Count);) {
                    var cost = (density * m_owed[at].Area);

                    if ((m_taken.Count > 0) && ((spent + cost) > RectangleVertices)) {
                        at++;
                        continue;
                    }
                    m_taken.Add(rect: m_owed.TakeAt(index: at), texels: m_texels);
                    spent += cost;
                }
                m_work.Rectangles = m_taken.Count;
                m_takenOptical = m_owedOptical;
                m_owedOptical = false;
            }
            m_work.Optical = ((completes || m_takenOptical) && (Optical is not null));
            Bind();

            var changes = (completes || (m_work.Rectangles > 0) || m_work.Optical || reallocated);

            if (changes) { Revision++; }
            return changes;
        }
        // The uploads whose work changed what the entry's receivers read (Finish), counted over its life.
        public long Revision { get; private set; }
        // Moves the views' binding revision when the pair readers bind is replaced.
        private void Bind() {
            var read = (m_holds ? ReadPair : m_front);

            if (!ReferenceEquals(objA: read, objB: m_bound)) {
                m_bound = read;
                m_owner.m_bindingRevision++;
            }
        }
        // Returns the rectangles and extinction an unsubmitted decision took from the owed ones.
        private void Restore() {
            if (m_taken.IsEmpty && !m_takenOptical) { return; }
            m_owed.Merge(other: m_taken, texels: m_texels);
            m_owedOptical |= m_takenOptical;
            m_taken.Clear();
            m_takenOptical = false;
        }
        // Ends a redraw before it lands, its lent pair returned to the spares.
        private void EndRedraw() {
            if (m_redraw?.Target is { } lent) { m_owner.Give(pair: lent); }
            m_redraw = null;
            m_pending.Clear();
        }
        // Owes the whole layer: a change no box bounds may have moved any caster.
        public void OweAll() {
            if (m_stands) {
                m_owed.OweAll();
                m_owedOptical = true;
            }
            if (m_redraw is { Started: true }) { m_pending.OweAll(); }
        }
        // Owes the places a caster was and is, whatever its box did: a static caster's change (SdfMeshDraw.SameCaster) or a
        // bent caster's flow can change its surface inside a box that stands. A side that held or holds no caster is null.
        public void OweCaster(in SdfMeshBox? before, in SdfMeshBox? after, bool glass = false) {
            if (m_redraw is { Started: true } redraw) { NotePending(redraw: in redraw, before: in before, after: in after, conceals: true); }
            if (!m_stands || m_owed.All || (m_texels <= 0)) { return; }
            if (before is { } was) { _ = m_owed.Owe(footprint: Footprint.Of(box: in was, camera: in m_camera, texels: m_texels), texels: m_texels); }
            if (after is { } now) {
                var covered = m_owed.Owe(footprint: Footprint.Of(box: in now, camera: in m_camera, texels: m_texels), texels: m_texels);

                m_owedOptical |= (covered && glass);
            }
        }
        // Judges one draw's change against where this entry last drew it, in the committed camera's texels: a draw that
        // appears or goes owes the rectangle it covers, and one that moves owes where it was drawn and where it is once it
        // has moved MoveTexels across the plane or along the light since. A union that conceals motion inside it (a slot
        // that is no rigid box) owes both ends whenever it moves, and also where it last stood when that differs from
        // where it was drawn. A redraw under way owes its own layers where the caster was and is, since a share already
        // drawn may hold it where it was.
        public void Note(int index, in SdfMeshBox? before, in SdfMeshBox? after, bool glass, bool conceals) {
            if (m_redraw is { Started: true } redraw) { NotePending(in redraw, in before, in after, conceals); }
            if (!m_stands || m_owed.All || (m_texels <= 0)) { return; }

            var camera = m_camera;
            var was = before is { } old ? Footprint.Of(in old, in camera, m_texels) : (Footprint?)null;
            var current = after is { } now ? Footprint.Of(in now, in camera, m_texels) : (Footprint?)null;
            var held = m_drawn.TryGetValue(index: index, value: out var drawn);
            var origin = held ? drawn : was;

            if (conceals || (origin is not { } prior) || (current is not { } to) || prior.Movable(in to)) {
                if (origin is { } previous) { Owe(in previous); }
                if (conceals && held && (was is { } immediate) && (drawn != immediate)) { Owe(in immediate); }
                if (current is { } next) {
                    Owe(in next);
                    m_drawn.Set(index: index, value: next);
                } else {
                    m_drawn.Remove(index: index);
                }
            } else if (!held) {
                m_drawn.Set(index: index, value: prior);
            }

            void Owe(in Footprint footprint) {
                if (m_owed.Owe(in footprint, m_texels) && glass) { m_owedOptical = true; }
            }
        }
        // Owes a redraw under way the places a changed caster was and is, in its own camera's texels.
        private void NotePending(in Redraw redraw, in SdfMeshBox? before, in SdfMeshBox? after, bool conceals) {
            if (m_pending.All) { return; }

            var camera = redraw.Camera;
            var was = ((before is { } box) ? Footprint.Of(box: in box, camera: in camera, texels: redraw.Texels) : (Footprint?)null);
            var now = ((after is { } moved) ? Footprint.Of(box: in moved, camera: in camera, texels: redraw.Texels) : (Footprint?)null);

            if (!conceals && (was is { } from) && (now is { } to) && !from.Movable(in to)) { return; }
            if (was is { } old) { _ = m_pending.Owe(in old, redraw.Texels); }
            if (now is { } current) { _ = m_pending.Owe(in current, redraw.Texels); }
        }
        // The shares one redraw takes: the shares that keep each under the upload's budget by the entry's measured
        // vertices, never fewer than the distant map's authored frames or the far entry's refresh period (the authored far
        // rate, farShadows.hertz, spreads a redraw over the frames of one of its periods). Unmeasured, the near and
        // secondary entries take a few shares for their smaller bounds. The far and distant entries take more shares.
        private int SlicesOf(SdfFrame frame, SdfUpdateRates rates) {
            var authored = Index switch {
                SdfMeshShadowCascades.DistantEntry when ((rates & SdfUpdateRates.ShadowDistant) != 0) => frame.DistantShadows.Slices,
                SdfMeshShadowCascades.FarEntry when ((rates & SdfUpdateRates.ShadowFar) != 0) => FarPeriodOf(frame: frame),
                _ => 1,
            };
            var unmeasured = (Index is SdfMeshShadowCascades.FarEntry or SdfMeshShadowCascades.DistantEntry) ? 16 : 4;
            var measured = ((Estimate is var whole and > 0L) ? (int)Math.Min(val1: SdfMeshOcclusion.MaxSlices, val2: ((whole + UploadVertices - 1L) / UploadVertices)) : unmeasured);

            return Math.Clamp(value: Math.Max(val1: authored, val2: measured), min: 1, max: SdfMeshOcclusion.MaxSlices);
        }
        // The frames between the far entry's refreshes of its moving casters at the authored rate.
        private static int FarPeriodOf(SdfFrame frame) =>
            Math.Clamp(value: (int)MathF.Round(x: (SdfUpdateRateTiers.EveryFrameHertz / (float)Math.Max(val1: frame.FarShadows.Hertz, val2: 1))), min: 1, max: SdfMeshOcclusion.MaxSlices);
        // The light turn held layers tolerate: the distant map's and the far entry's authored tolerance, and otherwise the
        // turn that moves the shadow of a caster as tall as the entry's reach by PenumbraShare of the penumbra the surface
        // pass draws for it, and one texel besides. The penumbra of a caster h above its receiver spans h times the light's
        // half-slope, which the filter takes up to its widest radius; the shadow moves h times the turn, so the tallest
        // caster bounds the lag, and a light with no size holds through a texel.
        private float TurnRadiansOf(SdfFrame frame, in SdfMeshShadowCamera camera, int texels, float reach, float slope) {
            var authored = Index switch {
                SdfMeshShadowCascades.DistantEntry => frame.DistantShadows.TurnRadians,
                SdfMeshShadowCascades.FarEntry => frame.FarShadows.TurnRadians,
                _ => 0f,
            };

            if (authored > 0f) { return authored; }

            var texel = ((2f * camera.HalfHeight) / Math.Max(val1: texels, val2: 1));
            var span = MathF.Max(x: reach, y: texel);
            var penumbra = MathF.Min(x: ((span * MathF.Max(x: slope, y: 0f)) / texel), y: SdfKernelInterfaces.MeshShadowFilterTexels);

            return ((texel * ((PenumbraShare * penumbra) + MoveTexels)) / span);
        }
        // Allocates the layers an entry needs at its texels; returns whether anything was allocated anew, which no
        // standing layer survives. What lacks memory (TryCreatePair,
        // TryCreateBuffer) sets m_waits and is asked for again at the next upload: new layers replace the standing ones
        // only once made, so an entry whose layers wait keeps the ones it has (or has none), and an extinction buffer
        // that waits leaves none, since a buffer of another side or plane cannot be read for the layers.
        private bool Allocate(SdfFrame frame, int texels) {
            // The cover draws glass into its depth (StopsFalling), so it holds no extinction.
            var optical = (FollowsMotion && !StopsFalling && frame.Program.HasGlassShadows);
            var color = (optical && frame.Program.HasColoredGlassShadows);
            var changed = ((m_texels != texels) || (m_front is null));

            if (changed) {
                if (m_owner.TryCreatePair(texels: texels, part: Part) is not { } made) {
                    m_waits = true;
                    return false;
                }
                ReleaseLayers();
                m_texels = texels;
                m_front = made;
                m_opticalInitialized = false;
            }
            // The glass stages index the buffer by the entry's side (SdfWorldPackage.ShadowOpticalTexelWords), so it is
            // replaced whenever the texels change, and they find the colour plane by its length
            // (SdfWorldPackage.ShadowOpticalBytes), so it is replaced whenever a drawn glass starts or stops casting colour.
            if ((optical != (Optical is not null)) || (optical && ((m_opticalTexels != texels) || (m_opticalColor != color)))) {
                var made = (optical ? m_owner.TryCreateBuffer(name: m_owner.Name(part: Part, detail: "optical"), sizeBytes: (ulong)OpticalBytes(texels: texels, color: color)) : null);

                if (optical && (made is null)) {
                    if (Optical is not null) {
                        ReleaseOptical();
                        m_owner.m_bindingRevision++;
                    }
                    m_waits = true;
                    return changed;
                }
                ReleaseOptical();
                m_opticalTexels = (optical ? texels : 0);
                m_opticalColor = color;
                Optical = made;
                if (Optical is { } created) { m_owner.Hold(bytes: (long)created.SizeBytes); }
                m_opticalInitialized = false;
                // The extinction is drawn with a whole layer, so a buffer allocated now needs one.
                m_stands = false;
                changed = true;
                m_owner.m_bindingRevision++;
            }

            return changed;
        }
        private void ReleaseOptical() {
            if (Optical is not { } held) { return; }
            m_owner.Hold(bytes: -(long)held.SizeBytes);
            m_owner.Retire(replaced: held);
            Optical = null;
            m_opticalTexels = 0;
            m_opticalColor = false;
        }
        public void ReleaseLayers() {
            EndRedraw();
            ReleaseOptical();
            m_owner.RetirePair(pair: m_front);
            m_front = null;
            m_stands = false;
            m_owed.Clear();
            m_taken.Clear();
            m_owedOptical = false;
            m_takenOptical = false;
        }
        // Draws nothing this upload: no view reads the entry's anchor, so a redraw under way ends and returns its pair.
        public void Idle() {
            Restore();
            EndRedraw();
            m_work = new Work { Share = -1 };
            m_admitted = false;
            m_recorded = false;
            m_holds = false;
            m_waits = false;
        }

        public void Record(nint commandBuffer, SdfFrame frame, int slot) {
            if (!m_holds || (m_front is not { } front)) { return; }
            m_recorded = true;

            var target = (m_work.Target ?? front);
            var read = (ReadPair ?? front);

            // A layer allocated or lent anew holds nothing: it is cleared, so a view binding it before it is drawn samples
            // the far plane, and left shader-readable.
            foreach (var layer in (ReadOnlySpan<Layer>)[front.Depth, front.Exit, target.Depth, target.Exit]) {
                if (layer.Layout == GpuImageLayout.Undefined) {
                    Clear(commandBuffer: commandBuffer, layer: layer);
                }
            }
            // A whole redraw spread over several uploads draws over the pair readers bind when its entry does not stand
            // (Admit borrows a pair only for one that does), and that pair's layers are part drawn until its last share:
            // each share before the last zeroes the bounds again, so they say nothing of layers the next share changes.
            if (m_admitted && !m_work.Completes && ReferenceEquals(objA: target, objB: read)) {
                target.BlocksZeroed = false;
            }
            ZeroBlocks(commandBuffer: commandBuffer, pair: front);
            ZeroBlocks(commandBuffer: commandBuffer, pair: target);

            var whole = new GpuPixelRect(Height: (uint)m_texels, Width: (uint)m_texels, X: 0, Y: 0);
            var motion = (FollowsMotion ? SdfMeshMotion.Any : SdfMeshMotion.Static);

            if (m_admitted) {
                Draw(commandBuffer: commandBuffer, frame: frame, slot: slot, kind: WholeKind, camera: in m_work.Camera, motion: motion,
                    share: m_work.Share, slices: m_work.Slices, pair: target, area: whole, clear: (m_work.Share == 0), tag: m_work.Tag);
                // A layer of the static casters alone drawn now may miss a caster absent from the records, whose landing
                // must then be owed to it (CasterChanged). An entry that follows motion hears every landing through the
                // records' motion, so its drawing is no such read.
                if (!FollowsMotion) { m_owner.m_tables.CastersRead(); }
                m_slicesDrawn = m_work.Slices;
                Rest(commandBuffer: commandBuffer, layer: target.Depth);
                Rest(commandBuffer: commandBuffer, layer: target.Exit);
            }

            var camera = ReaderCamera;

            // A rectangle of the static casters alone is drawn over the records as they stand, so it may miss a caster
            // absent from them as a whole redraw may.
            if (!FollowsMotion && (m_work.Rectangles > 0)) { m_owner.m_tables.CastersRead(); }
            for (var at = 0; (at < m_work.Rectangles); at++) {
                var rect = m_taken[at];
                var area = new GpuPixelRect(Height: (uint)(rect.Y1 - rect.Y0), Width: (uint)(rect.X1 - rect.X0), X: rect.X0, Y: rect.Y0);

                Draw(commandBuffer: commandBuffer, frame: frame, slot: slot, kind: (FirstRectangleKind + at), camera: in camera, motion: motion,
                    share: 0, slices: 1, pair: read, area: area, clear: true, tag: rect.Area);
            }
            if (m_work.Optical) {
                Extinction(commandBuffer: commandBuffer, frame: frame, slot: slot, camera: in camera, area: whole, pair: read, optical: Optical!);
            }
            Rest(commandBuffer: commandBuffer, layer: read.Depth);
            Rest(commandBuffer: commandBuffer, layer: read.Exit);

            // The bounds of the pair receivers bind follow what this upload drew into it (Pair's invariant): every block
            // where a whole redraw lands, else the blocks each rectangle can change and, under an extinction drawn again,
            // every block's glass flag.
            var reducing = false;

            if (Completes) {
                Reduce(commandBuffer: commandBuffer, slot: slot, pair: read, area: whole, flagsOnly: false, reducing: ref reducing);
            } else {
                for (var at = 0; (at < m_work.Rectangles); at++) {
                    var rect = m_taken[at];

                    Reduce(commandBuffer: commandBuffer, slot: slot, pair: read, flagsOnly: false, reducing: ref reducing,
                        area: new GpuPixelRect(Height: (uint)(rect.Y1 - rect.Y0), Width: (uint)(rect.X1 - rect.X0), X: rect.X0, Y: rect.Y0));
                }
                if (m_work.Optical) {
                    Reduce(commandBuffer: commandBuffer, slot: slot, pair: read, area: whole, flagsOnly: true, reducing: ref reducing);
                }
            }
            if (reducing) {
                m_owner.m_gpu.Recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: read.Blocks.BufferHandle,
                    sourceAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), sourceStageMask: GpuStage.ComputeShader,
                    destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
            }
        }
        // Zeroes a pair's block bounds where they owe it (Pair.BlocksZeroed), before anything reads or reduces them: a zero
        // record says nothing (frame/sdf-shadow-blocks.hlsli). Leaves them shader-readable.
        private void ZeroBlocks(nint commandBuffer, Pair pair) {
            if (pair.BlocksZeroed) { return; }

            var recorder = m_owner.m_gpu.Recorder;

            recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: pair.Blocks.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
            recorder.ClearStorageBuffer(commandBufferHandle: commandBuffer, bufferHandle: pair.Blocks.BufferHandle, sizeBytes: pair.Blocks.SizeBytes);
            recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: pair.Blocks.BufferHandle,
                sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
            pair.BlocksZeroed = true;
        }
        // Reduces a pair's block bounds from its layers, which rest shader-readable, over the blocks whose bounds an area
        // of its texels can change: each block whose own texels or apron meet the area (every block for the whole
        // layer); or, with flagsOnly, rewrites those blocks' glass flags from the entry's extinction and leaves their
        // planes and bounds. The first reduction of an upload binds the kernel and the slot's set and opens the bounds for
        // writing, which the caller closes; each later one is ordered behind the one before it, since their blocks can
        // overlap.
        private void Reduce(nint commandBuffer, int slot, Pair pair, GpuPixelRect area, bool flagsOnly, ref bool reducing) {
            var tables = m_owner.m_tables;
            var gpu = m_owner.m_gpu;
            var recorder = gpu.Recorder;
            var pipeline = tables.Pipeline(kernel: SdfKernel.ShadowBlocks);
            var edge = SdfWorldPackage.ShadowBlockEdge;
            var apron = (uint)SdfKernelInterfaces.MeshShadowBlockApron;
            var last = ((uint)m_texels - 1u);
            var firstX = ((uint)Math.Max(val1: 0L, val2: ((long)area.X - apron)) / edge);
            var firstY = ((uint)Math.Max(val1: 0L, val2: ((long)area.Y - apron)) / edge);
            var lastX = (Math.Min(val1: last, val2: ((((uint)area.X + area.Width) - 1u) + apron)) / edge);
            var lastY = (Math.Min(val1: last, val2: ((((uint)area.Y + area.Height) - 1u) + apron)) / edge);

            if ((area.Width == 0u) || (area.Height == 0u) || (m_texels <= 0)) { return; }
            if (!reducing) {
                var set = m_blockSets[slot];
                var layout = SdfWorldInterfaces.ShadowBlocksLayout;

                gpu.Bindings.WriteSampledImage(arrayElement: 0, binding: SdfKernelInterfaces.BindingOf(layout: layout, member: SdfKernelInterfaces.ShadowBlocksDepth),
                    descriptorSetHandle: set, imageViewHandle: pair.Depth.Image.ImageViewHandle);
                gpu.Bindings.WriteSampledImage(arrayElement: 0, binding: SdfKernelInterfaces.BindingOf(layout: layout, member: SdfKernelInterfaces.ShadowBlocksExit),
                    descriptorSetHandle: set, imageViewHandle: pair.Exit.Image.ImageViewHandle);
                // An extinction no upload has cleared holds nothing to read: the filler, which ends before a tile bitmap,
                // marks no glass.
                tables.WriteInterfaceBuffer(buffer: ((m_opticalInitialized ? Optical : null) ?? tables.DummyBuffer), layout: layout, member: SdfKernelInterfaces.ShadowBlocksOptical, set: set);
                tables.WriteInterfaceBuffer(buffer: pair.Blocks, layout: layout, member: SdfKernelInterfaces.ShadowBlocksWritten, set: set);
                recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: pair.Blocks.BufferHandle,
                    sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: GpuStage.ComputeShader,
                    destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader);
                recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, pipelineHandle: pipeline.Handle);
                recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, descriptorSetHandle: set,
                    group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
                reducing = true;
            } else {
                recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: pair.Blocks.BufferHandle,
                    sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                    destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader);
            }

            recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle,
                index: ((firstX | (firstY << 8)) | (flagsOnly ? (1u << SdfKernelInterfaces.MeshShadowBlockFlagsOnlyShift) : 0u)),
                groupCountX: ((lastX - firstX) + 1u), groupCountY: ((lastY - firstY) + 1u));
            m_owner.m_tables.StampShadowStep(commandBuffer: commandBuffer, kind: StepBlocks, slot: slot);
            m_blockReductions++;
            m_blocksReduced += (long)(((lastX - firstX) + 1u) * ((lastY - firstY) + 1u));
        }
        // Copies the window of the depth layer receivers read after this upload about a point into a slot's words and its
        // readback (SdfKernel.ShadowWindow), through the camera that layer was drawn from, the window's texels a stride
        // apart so it spans `radius` metres each way at any texels; records the camera, texels and window into the slot.
        // Returns false, recording nothing, for an entry no view reads this upload, one with no layer drawn to read, or
        // a point its layer does not hold. Recorded after Record, so the layer rests shader-readable.
        public bool RecordWindow(nint commandBuffer, int slot, Vector3 point, float radius, ShelterSlot shelter) {
            var camera = ReaderCamera;

            if (!m_holds || (m_windowSets.Length == 0) || (camera.HalfHeight <= 0f) || (ReadPair is not { } pair) || (m_texels <= 0)) { return false; }

            var relative = (point - camera.Position);
            var u = (Vector3.Dot(relative, camera.Right) / camera.HalfHeight);
            var v = (Vector3.Dot(relative, camera.Up) / camera.HalfHeight);
            var depth = Vector3.Dot(relative, camera.Forward);

            if ((MathF.Abs(u) >= 1f) || (MathF.Abs(v) >= 1f) || (depth <= camera.Near) || (depth >= camera.Far)) { return false; }

            const int Edge = SdfKernelInterfaces.ShadowWindowEdge;
            var texel = ((2f * camera.HalfHeight) / m_texels);
            var stride = Math.Clamp(value: (int)MathF.Ceiling(x: ((2f * radius) / (texel * Edge))), min: 1, max: 256);
            var span = (Edge * stride);
            var firstX = Math.Clamp(value: ((int)MathF.Floor(x: (((u * 0.5f) + 0.5f) * m_texels)) - (span / 2)), min: 0, max: Math.Max(val1: 0, val2: (m_texels - span)));
            var firstY = Math.Clamp(value: ((int)MathF.Floor(x: ((0.5f - (v * 0.5f)) * m_texels)) - (span / 2)), min: 0, max: Math.Max(val1: 0, val2: (m_texels - span)));
            var gpu = m_owner.m_gpu;
            var recorder = gpu.Recorder;
            var tables = m_owner.m_tables;
            var bytes = (ulong)(Edge * Edge * sizeof(float));

            // A slot keeps what it has. Publish open shelter until both ends of the copy are available.
            shelter.Words ??= m_owner.TryCreateBuffer(name: m_owner.Name(part: "shelter", detail: "words", index: slot), sizeBytes: bytes);
            if (shelter.Words is null) { m_waits = true; return false; }
            shelter.Readback ??= m_owner.Counted(GpuMemoryProvisioning.TryDeferred(
                state: (Buffers: gpu.BufferFactory, Name: m_owner.Name(part: "shelter", detail: "readback", index: slot), Bytes: bytes),
                create: static state => state.Buffers.CreateReadback(name: state.Name, sizeBytes: state.Bytes)));
            if (shelter.Readback is null) { m_waits = true; return false; }

            var set = m_windowSets[slot];
            var layout = SdfWorldInterfaces.ShadowWindowLayout;
            var pipeline = tables.Pipeline(kernel: SdfKernel.ShadowWindow);

            gpu.Bindings.WriteSampledImage(arrayElement: 0, binding: SdfKernelInterfaces.BindingOf(layout: layout, member: SdfKernelInterfaces.ShadowWindowDepth),
                descriptorSetHandle: set, imageViewHandle: pair.Depth.Image.ImageViewHandle);
            tables.WriteInterfaceBuffer(buffer: shelter.Words, layout: layout, member: SdfKernelInterfaces.ShadowWindowWritten, set: set);
            // The slot's previous copy read the words out at the transfer stage, a completed submission ago.
            recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: shelter.Words.BufferHandle,
                sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, pipelineHandle: pipeline.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, descriptorSetHandle: set,
                group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
            recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle,
                index: (((uint)firstX | ((uint)firstY << SdfKernelInterfaces.ShadowWindowRowShift)) | ((uint)(stride - 1) << SdfKernelInterfaces.ShadowWindowStrideShift)),
                groupCountX: 1u, groupCountY: 1u);
            GpuReadbackCopy.Record(recorder: recorder, commandBuffer: commandBuffer, source: shelter.Words, sourceAccess: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader,
                destination: shelter.Readback, sizeBytes: bytes);
            shelter.Camera = camera;
            shelter.Texels = m_texels;
            shelter.FirstX = firstX;
            shelter.FirstY = firstY;
            shelter.Stride = stride;
            return true;
        }
        // Selects a drawing's draws on the GPU and draws them into a pair's two layers within an area of its texels: the
        // entry depth (back-face culled where the draw encloses a solid), then the exit layer. The light camera is the
        // entry's; an area less than the whole layer draws through a viewport of its own, from the camera of that
        // rectangle of the plane, so its texels land where the whole camera puts them, and keeps only the casters in that
        // rectangle's box. A drawing that clears clears the area first; one that loads draws over what the layers hold.
        private void Draw(nint commandBuffer, SdfFrame frame, int slot, int kind, in SdfMeshShadowCamera camera, SdfMeshMotion motion, int share, int slices,
            Pair pair, GpuPixelRect area, bool clear, long tag) {
            var recorder = m_owner.m_gpu.Recorder;
            var selection = m_selections[kind];
            var count = m_owner.m_tables.MeshDrawCount;
            var set = m_meshSets[kind][slot];
            var (drawn, aspect, cull) = Through(camera: in camera, area: area);

            Stage(frame: frame, slot: slot, kind: kind, blockCamera: in drawn, aspect: aspect, detailCamera: in camera, cull: in cull, motion: motion, share: share, slices: slices, optical: null, tag: tag);
            Move(commandBuffer: commandBuffer, layer: pair.Depth, to: GpuImageLayout.DepthAttachment);
            Move(commandBuffer: commandBuffer, layer: pair.Exit, to: GpuImageLayout.DepthAttachment);
            if (count > 0) {
                selection.RecordEarly(commandBuffer: commandBuffer, pipeline: m_owner.m_tables.OcclusionPipeline, recorder: recorder, set: m_occlusionSets[OcclusionSetOf(kind: kind, slot: slot, phase: 0)][0]);
            }
            m_owner.m_tables.StampShadowStep(commandBuffer: commandBuffer, kind: StepSelect, slot: slot);
            recorder.BeginRenderPass(area: area, commandBufferHandle: commandBuffer, framebuffer: (clear ? pair.Depth.Clear : pair.Depth.Load));
            if (count > 0) {
                Phase(commandBuffer: commandBuffer, phase: 0, pipeline: m_owner.m_tables.ShadowPipeline, selection: selection, set: set);
                Phase(commandBuffer: commandBuffer, phase: SdfKernelInterfaces.MeshShadowCulledEntryPhase, pipeline: m_owner.m_tables.ShadowEntryPipeline, selection: selection, set: set);
            }
            recorder.EndRenderPass(commandBufferHandle: commandBuffer);
            m_owner.m_tables.StampShadowStep(commandBuffer: commandBuffer, kind: StepDepth, slot: slot);
            // The exit layer: front-face culled solids, then sheets and clipped draws unculled.
            recorder.BeginRenderPass(area: area, commandBufferHandle: commandBuffer, framebuffer: (clear ? pair.Exit.Clear : pair.Exit.Load));
            if (count > 0) {
                Phase(commandBuffer: commandBuffer, phase: 2, pipeline: m_owner.m_tables.ShadowExitPipeline, selection: selection, set: set);
                Phase(commandBuffer: commandBuffer, phase: 3, pipeline: m_owner.m_tables.ShadowPipeline, selection: selection, set: set);
            }
            recorder.EndRenderPass(commandBufferHandle: commandBuffer);
            m_owner.m_tables.StampShadowStep(commandBuffer: commandBuffer, kind: StepExit, slot: slot);
        }
        // The camera an area of the entry's plane draws through, its aspect, and the cull that keeps the casters its box
        // may hold: the entry's own camera for the whole layer.
        private (SdfMeshShadowCamera Camera, float Aspect, SdfMeshCull Cull) Through(in SdfMeshShadowCamera camera, GpuPixelRect area) {
            var cullsNothing = (m_owner.m_decidedFrame?.MeshCull == SdfMeshCullLevel.Off);

            if ((area.Width == (uint)m_texels) && (area.Height == (uint)m_texels)) {
                return (camera, 1f, (cullsNothing ? SdfMeshCull.None : SdfMeshCull.OfLightBox(cascade: in camera)));
            }

            var texel = ((2f * camera.HalfHeight) / m_texels);
            var centreU = ((area.X + (0.5f * area.Width)) - (0.5f * m_texels));
            var centreV = ((0.5f * m_texels) - (area.Y + (0.5f * area.Height)));
            var drawn = camera with {
                HalfHeight = (0.5f * area.Height * texel),
                Position = ((camera.Position + (camera.Right * (centreU * texel))) + (camera.Up * (centreV * texel))),
            };
            // Clip both axes to the rectangle the draw can touch. Widening a narrow update to
            // a square sends unrelated casters through the depth and exit passes.
            var halfWidth = (0.5f * area.Width * texel);

            return (drawn, (((float)area.Width) / area.Height), (cullsNothing ? SdfMeshCull.None : SdfMeshCull.OfLightBox(cascade: in drawn, halfWidth: halfWidth)));
        }
        // Writes a drawing's pass block and its mesh and selection sets, and stages its selection.
        private void Stage(SdfFrame frame, int slot, int kind, in SdfMeshShadowCamera blockCamera, float aspect, in SdfMeshShadowCamera detailCamera, in SdfMeshCull cull,
            SdfMeshMotion motion, int share, int slices, IGpuBuffer? optical, long tag) {
            var tables = m_owner.m_tables;
            var selection = m_selections[kind];
            var count = tables.MeshDrawCount;
            var set = m_meshSets[kind][slot];
            var block = m_owner.m_block.AsSpan();
            var detail = ((frame.MeshDetail == SdfMeshDetailLevel.Auto) ? SdfMeshDetail.Of(cascade: in detailCamera, texels: m_texels) : SdfMeshDetail.Forced(level: (((int)frame.MeshDetail) - 1)));

            block.Clear();
            SdfFrameBlock.Write(block: block, frame: frame, height: (uint)m_texels, selection: tables.ViewLightsOf(frame: frame, view: 0), tables: tables.PassValues, view: 0, width: (uint)m_texels);
            SdfFrameBlock.WriteShadowCamera(block: block, camera: in blockCamera, texels: m_texels, aspect: aspect);
            SdfFrameBlock.WriteWorkCounterRow(block: block, row: GpuKernelCounters.DisabledRow);
            SdfFrameBlock.WriteWorkCounterDetailRow(block: block, row: GpuKernelCounters.DisabledRow);
            m_blocks[kind][slot].Write<byte>(data: block);
            if (count == 0) { return; }

            var bound = m_meshSetBuffers[kind][slot];

            tables.WriteMeshTables(bound: bound, set: set, slot: tables.CurrentSlot);
            tables.WriteMeshWorkCounters(bound: ref bound[SdfWorldTables.MeshSetCounters], counters: m_owner.m_counters, set: set);
            tables.WriteMeshBuffer(bound: ref bound[SdfWorldTables.MeshSetVisibility], buffer: tables.DummyBuffer, member: SdfWorldPackage.VisibilityRecords, set: set);
            tables.WriteMeshAccumulation(bound: ref bound[SdfWorldTables.MeshSetGlassSums], buffer: tables.DummyBuffer, set: set);
            SdfMeshOcclusion.Unbind(bound: m_meshSetOcclusion[kind][slot], boundTarget: ref m_meshSetTargets[kind][slot], first: 0, set: set, tables: tables);
            selection.Stage(tables: tables, count: count, width: (uint)m_texels, height: (uint)m_texels, slot: slot, cull: in cull, detail: in detail, held: tables.HoldsFrame,
                glass: false, occlude: false, audience: m_owner.m_casterAudience, splitExit: true, motion: motion, slice: share, slices: slices, tag: tag, glassCasts: StopsFalling);
            selection.BindDraws(tables: tables, set: set, bound: m_meshSetOcclusion[kind][slot]);
            for (var phase = 0; (phase < OcclusionSets); phase++) {
                var at = OcclusionSetOf(kind: kind, slot: slot, phase: phase);
                var occlusionSet = m_occlusionSets[at][0];
                var occlusionBound = m_occlusionSetBuffers[at];

                tables.WriteMeshTables(bound: occlusionBound, set: occlusionSet, slot: tables.CurrentSlot);
                tables.WriteMeshWorkCounters(bound: ref occlusionBound[SdfWorldTables.MeshSetCounters], counters: m_owner.m_counters, set: occlusionSet);
                tables.WriteMeshBuffer(bound: ref occlusionBound[SdfWorldTables.MeshSetVisibility], buffer: tables.DummyBuffer, member: SdfWorldPackage.VisibilityRecords, set: occlusionSet);
                tables.WriteMeshAccumulation(bound: ref occlusionBound[SdfWorldTables.MeshSetGlassSums], buffer: (((phase == 0) ? optical : null) ?? tables.DummyBuffer), set: occlusionSet);
                selection.Bind(bound: occlusionBound, boundTarget: ref m_occlusionSetTargets[at], first: SdfWorldTables.MeshSetBuffers, set: occlusionSet, tables: tables, target: tables.SampledFiller.ImageViewHandle);
            }
        }
        // Clears an entry's glass extinction and draws every glass draw's into it against a pair's final depth, which the
        // glass fragment samples (its own attachment is the pair's exit layer, whose test the glass fragment's zero depth
        // always fails, so only its side effects land).
        private void Extinction(nint commandBuffer, SdfFrame frame, int slot, in SdfMeshShadowCamera camera, GpuPixelRect area, Pair pair, IGpuBuffer optical) {
            var tables = m_owner.m_tables;
            var recorder = m_owner.m_gpu.Recorder;
            var selection = m_selections[OpticalKind];
            var glassSet = m_glassSets[slot];
            var bound = m_glassSetBuffers[slot];
            var full = !m_opticalInitialized;

            if (tables.MeshDrawCount == 0) { return; }
            Stage(frame: frame, slot: slot, kind: OpticalKind, blockCamera: in camera, aspect: 1f, detailCamera: in camera,
                cull: ((frame.MeshCull == SdfMeshCullLevel.Off) ? SdfMeshCull.None : SdfMeshCull.OfLightBox(cascade: in camera)), motion: SdfMeshMotion.Any, share: 0, slices: 1, optical: optical, tag: 0L);
            selection.RecordEarly(commandBuffer: commandBuffer, pipeline: tables.OcclusionPipeline, recorder: recorder, set: m_occlusionSets[OcclusionSetOf(kind: OpticalKind, slot: slot, phase: 0)][0]);
            recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: optical.BufferHandle,
                sourceAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), sourceStageMask: (GpuStage.ComputeShader | GpuStage.FragmentShader),
                destinationAccessMask: (full ? GpuAccess.TransferWrite : (GpuAccess.ShaderRead | GpuAccess.ShaderWrite)), destinationStageMask: (full ? GpuStage.Transfer : GpuStage.ComputeShader));
            if (full) {
                recorder.ClearStorageBuffer(commandBufferHandle: commandBuffer, bufferHandle: optical.BufferHandle, sizeBytes: optical.SizeBytes);
                m_opticalInitialized = true;
            } else {
                selection.RecordOpticalClear(recorder: recorder, commandBuffer: commandBuffer, pipeline: tables.OcclusionPipeline,
                    set: m_occlusionSets[OcclusionSetOf(kind: OpticalKind, slot: slot, phase: 0)][0], side: (uint)m_texels);
            }
            recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: optical.BufferHandle,
                sourceAccessMask: (full ? GpuAccess.TransferWrite : GpuAccess.ShaderWrite), sourceStageMask: (full ? GpuStage.Transfer : GpuStage.ComputeShader),
                destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: (GpuStage.FragmentShader | GpuStage.ComputeShader));

            tables.WriteMeshTables(bound: bound, set: glassSet, slot: tables.CurrentSlot);
            tables.WriteMeshWorkCounters(bound: ref bound[SdfWorldTables.MeshSetCounters], counters: m_owner.m_counters, set: glassSet);
            tables.WriteMeshBuffer(bound: ref bound[SdfWorldTables.MeshSetVisibility], buffer: tables.DummyBuffer, member: SdfWorldPackage.VisibilityRecords, set: glassSet);
            tables.WriteMeshAccumulation(bound: ref bound[SdfWorldTables.MeshSetGlassSums], buffer: optical, set: glassSet);
            SdfMeshOcclusion.Unbind(bound: m_glassSetOcclusion[slot], boundTarget: ref m_glassSetTargets[slot], first: 0, set: glassSet, tables: tables);
            tables.WriteMeshTarget(bound: ref m_glassSetTargets[slot], set: glassSet, view: pair.Depth.Image.ImageViewHandle);
            selection.BindDraws(tables: tables, set: glassSet, bound: m_glassSetOcclusion[slot]);
            Move(commandBuffer: commandBuffer, layer: pair.Depth, to: GpuImageLayout.ShaderReadOnly);
            Move(commandBuffer: commandBuffer, layer: pair.Exit, to: GpuImageLayout.DepthAttachment);
            // The exit layer's framebuffer that loads it: the pass clears nothing.
            recorder.BeginRenderPass(area: area, commandBufferHandle: commandBuffer, framebuffer: pair.Exit.Load);
            Phase(commandBuffer: commandBuffer, phase: GlassPhase, pipeline: tables.ShadowGlassPipeline, selection: selection, set: glassSet);
            recorder.EndRenderPass(commandBufferHandle: commandBuffer);
            recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: optical.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.FragmentShader,
                destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: (GpuStage.FragmentShader | GpuStage.ComputeShader));
            tables.StampShadowStep(commandBuffer: commandBuffer, kind: StepOptical, slot: slot);
        }
        private void Phase(nint commandBuffer, int phase, IGpuPipeline pipeline, SdfMeshOcclusion selection, nint set) {
            var recorder = m_owner.m_gpu.Recorder;

            recorder.BindPipeline(bindPoint: GpuBindPoint.Graphics, commandBufferHandle: commandBuffer, pipelineHandle: pipeline.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Graphics, commandBufferHandle: commandBuffer, descriptorSetHandle: set,
                group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
            selection.RecordDraws(commandBuffer: commandBuffer, phase: phase, pipeline: pipeline, recorder: recorder);
        }
        // Clears a layer through its framebuffer whose render pass clears its depth to the far plane, and leaves it
        // shader-readable.
        private void Clear(nint commandBuffer, Layer layer) {
            var recorder = m_owner.m_gpu.Recorder;

            Move(commandBuffer: commandBuffer, layer: layer, to: GpuImageLayout.DepthAttachment);
            recorder.BeginRenderPass(area: new GpuPixelRect(Height: layer.Image.Height, Width: layer.Image.Width, X: 0, Y: 0), commandBufferHandle: commandBuffer, framebuffer: layer.Clear);
            recorder.EndRenderPass(commandBufferHandle: commandBuffer);
            Rest(commandBuffer: commandBuffer, layer: layer);
        }
        // Leaves a layer shader-readable, the layout every view's submission samples it in.
        private void Rest(nint commandBuffer, Layer layer) => Move(commandBuffer: commandBuffer, layer: layer, to: GpuImageLayout.ShaderReadOnly);
        private void Move(nint commandBuffer, Layer layer, GpuImageLayout to) {
            if (layer.Layout == to) { return; }
            var (sourceAccess, sourceStage) = Use(layout: layer.Layout);
            var (destinationAccess, destinationStage) = Use(layout: to);

            m_owner.m_gpu.Recorder.TransitionImageLayout(commandBufferHandle: commandBuffer, imageHandle: layer.Image.ImageHandle, oldLayout: layer.Layout, newLayout: to,
                sourceAccessMask: sourceAccess, sourceStageMask: sourceStage, destinationAccessMask: destinationAccess, destinationStageMask: destinationStage);
            layer.Layout = to;
        }
        // The accesses and stages a layout is used by here: a depth attachment by the raster's depth tests, a shader-readable
        // image by every shader stage that samples it (the glass fragment here, the views' compute passes after).
        private static (GpuAccess Access, GpuStage Stage) Use(GpuImageLayout layout) => layout switch {
            GpuImageLayout.DepthAttachment => ((GpuAccess.DepthAttachmentRead | GpuAccess.DepthAttachmentWrite), GpuStage.FragmentTests),
            GpuImageLayout.ShaderReadOnly => (GpuAccess.ShaderRead, (GpuStage.FragmentShader | GpuStage.ComputeShader)),
            _ => (GpuAccess.None, GpuStage.TopOfPipe),
        };

        public void Submitted(int slot) {
            foreach (var selection in m_selections) { selection.Submitted(slot: slot); }
            if (!m_holds || !m_recorded) { return; }

            var counts = m_work.Counts;

            if (m_admitted && (m_redraw is { } redraw)) {
                counts?.Count(kind: (m_work.Completes ? m_kinds.Static : m_kinds.Share));
                if (m_work.Completes) {
                    // The lent pair takes the entry's place, and the entry's old pair goes to the spares.
                    if (redraw.Target is { } lent) {
                        if (m_front is { } replaced) { m_owner.Give(pair: replaced); }
                        m_front = lent;
                    }
                    m_redraw = null;
                    m_camera = m_work.Camera;
                    m_cell = m_work.Cell;
                    m_stands = true;
                    m_heldUploads = 0;
                    // The new layer answers every move before its redraw; what moved while it drew is owed now, and where
                    // it drew each caster is unknown until it moves again.
                    m_owed.Clear();
                    m_owed.Merge(other: m_pending, texels: m_texels);
                    m_pending.Clear();
                    m_owedOptical = false;
                    m_drawn.Clear();
                } else {
                    m_redraw = redraw with { Next = (redraw.Next + 1) };
                }
            }
            if (m_work.Rectangles > 0) { counts?.Count(kind: m_kinds.Live); }
            if (!m_admitted && (m_work.Rectangles == 0)) {
                counts?.Count(kind: m_kinds.Held);
                m_heldUploads++;
            }
            m_taken.Clear();
            m_takenOptical = false;
            m_recorded = false;
        }
        public void Completed(int slot) {
            foreach (var selection in m_selections) { selection.Completed(slot: slot); }
        }
        // A whole drawing's measured vertices: a share of the redraw its tag names, out of the shares the tag holds, which
        // sets the entry's expected whole and, once every share of the redraw is read, its last whole.
        private void MeasuredWhole(long tag, ulong vertices) {
            var slices = (int)(tag & ((1L << SliceBits) - 1L));
            var serial = (tag >> SliceBits);

            if (slices <= 0) { return; }
            m_wholeVertices = (long)Math.Min(val1: (ulong)long.MaxValue / 2UL, val2: (vertices * (ulong)slices));
            m_owner.m_indexVertices[Index] = m_wholeVertices;
            if (serial != m_measuringSerial) {
                m_measuringSerial = serial;
                m_measuringVertices = 0L;
                m_measuringShares = 0;
            }
            m_measuringVertices += (long)vertices;
            if (++m_measuringShares == slices) { m_lastWholeVertices = m_measuringVertices; }
        }
        // A rectangle drawing's measured vertices, its tag the texels it covered.
        private void MeasuredRectangle(long tag, ulong vertices) {
            m_rectVertices += (long)vertices;
            m_rectArea += Math.Max(val1: tag, val2: 1L);
            m_rectDrawings++;
        }
        public string Describe() => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"shadow.{EntryNames[Index]}=half{m_camera.HalfHeight:0.#}m/texels{m_texels}/stands{(m_stands ? 1 : 0)}/held{m_heldUploads}/redraw{(m_redraw is { } r ? $"{r.Next}of{r.Slices}{((r.Target is null) ? string.Empty : "lent")}" : "-")}/owed{(m_owed.All ? "all" : $"{m_owed.Count}:{m_owed.Area}texels")}/tri{m_lastWholeVertices / 3}in{m_slicesDrawn}/rect-tri{((m_rectDrawings > 0) ? ((m_rectVertices / m_rectDrawings) / 3) : 0)}x{m_rectDrawings}/ended-turn{m_endedByTurn}-cell{m_endedByCell}-static{m_endedByStatic}-fit{m_endedByFit}-moved{m_endedByMotion}/blocks{m_blocksReduced}in{m_blockReductions}{((Optical is not null) ? (m_opticalColor ? "/optical-color" : "/optical") : string.Empty)}{(m_waits ? "/memory-waits" : string.Empty)}");

        public void Dispose() {
            ReleaseLayers();
            foreach (var selection in m_selections) { selection.Dispose(); }
            m_selectionStorage.Dispose();
            m_owner.m_gpu.Bindings.DestroyPool(poolHandle: m_pool);
            foreach (var blocks in m_blocks) {
                foreach (var block in blocks) { block?.Dispose(); }
            }
        }
    }
}
