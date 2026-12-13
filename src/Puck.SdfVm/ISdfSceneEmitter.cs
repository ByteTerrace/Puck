using System.Numerics;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The presentation context used to compose field geometry.</summary>
/// <param name="Probe">An offline diagnostic emission; ordinary composition never probes a worst-case scene.</param>
/// <param name="RenderOrigin">The render-relative origin an emitter authoring render-relative geometry should
/// subtract from world-space positions before emitting. <see cref="Vector3.Zero"/> today (every current host anchors
/// render-relative space at its spawn cell) — reserved for a future emitter that needs it.</param>
/// <param name="ParkPosition">Where a hidden/unused dynamic-transform slot should sit this frame (a "parked" position
/// far outside anything a view or the bake reaches) — the composed value a well-behaved
/// <see cref="ISdfSceneEmitter.PackDynamicTransforms"/> writes for any slot it isn't actively using this frame.</param>
/// <param name="InterpolationAlpha">The fraction in <c>[0, 1)</c> toward the current fixed simulation tick — the same
/// value <see cref="ISdfFrameSource.CaptureFrame"/> received this call, threaded down so an emitter that needs to
/// pose anchor-driven content (a camera rig following a live body, a smoothed pose read straight from sim state
/// rather than from an already-alpha-baked owner field) has it without reaching into host-private state. 0 for the
/// offline probe emission (<see cref="SdfEmitContext.Probe"/> — there is no simulation tick to interpolate
/// toward). Most emitters ignore it (their content is already baked into a render-relative transform upstream,
/// like <c>OverworldFrameSource.PackPlayerRenderTransforms</c>) — it exists for the emitter that needs the raw
/// fraction itself.</param>
public readonly record struct SdfEmitContext(
    bool Probe,
    Vector3 RenderOrigin,
    Vector3 ParkPosition,
    float InterpolationAlpha = 0f
);
/// <summary>A world geometry source. PrepareFrame reconciles its live state, Emit builds its field assets, and PackDynamicTransforms poses them. Rigid mesh copies do not enter the program.</summary>
public interface ISdfSceneEmitter {
    /// <summary>Reconciles live instances before the composition reads revisions and seats.</summary>
    void PrepareFrame() { }

    /// <summary>Gets the seat space this emitter takes its dynamic-transform slots from (<see cref="SdfSlotSeats"/>), or
    /// <see langword="null"/>, the default, for an emitter that takes none. Every slot it writes in
    /// <see cref="PackDynamicTransforms"/>, and every slot it bakes into the program, lies in a seat it holds there, so a
    /// slot keeps its row for as long as its owner holds the seat, whatever any other owner does. Every emitter of one
    /// composition that takes slots takes them from one space, over which the composition lays its table and seats its
    /// rigid copies' roots. It must stay the same for the emitter's lifetime.</summary>
    SdfSlotSeats? Seats => null;

    /// <summary>Gets the local geometry slots whose meshes are templates, drawn only by their copies.</summary>
    IReadOnlyList<int> MeshAssetSlots => [];
    /// <summary>Gets the instance ranges of the composed program that hold static templates, each drawn only by the
    /// copies that name its range (<see cref="SdfMeshInstance.TemplateRange"/>). A template no copy names this frame
    /// (a creation a responding row can show and does not) draws nothing: without its range here its groups would draw
    /// as ordinary static geometry, where the template was emitted. A copy that moves to a template whose mesh has not
    /// landed keeps drawing the one it drew, with the same motion identity at the same index, until it does
    /// (<see cref="SdfMeshPathBake"/>'s stand-ins).</summary>
    IReadOnlyList<SdfMeshTemplateRange> MeshTemplateRanges => [];
    /// <summary>Gets the dynamic slots each form of an owner with several forms rides, as the latest
    /// <see cref="PackDynamicTransforms"/> placed them (<see cref="SdfMeshFormRange"/>): the bake draws one form of each
    /// owner, the one it drew until every group of the named one has landed, and keeps the others baked and resident.
    /// An owner with one form is not listed. The default, an empty list, is correct for an emitter whose geometry has no
    /// alternatives.</summary>
    IReadOnlyList<SdfMeshFormRange> MeshForms => [];
    /// <summary>Gets the rigid copies posed by the latest pack, which may add or remove copies: the host reads the roster
    /// after every emitter has packed.</summary>
    IReadOnlyList<SdfMeshInstance> MeshInstances => [];
    /// <summary>Gets how many of <see cref="MeshInstances"/> are previews (<see cref="SdfMeshInstance.Preview"/>), which a
    /// view discards unless its preview range shows them, so a frame with none lets its views draw their opaque meshes
    /// with early depth. The default, zero, is correct for an emitter whose copies are never previews.</summary>
    int MeshPreviewCount => 0;
    /// <summary>Gets the indices into <see cref="MeshInstances"/> of the copies whose row the latest
    /// <see cref="PackDynamicTransforms"/> rewrote, each at most once, so the composition reads those copies alone while
    /// <see cref="MeshInstancesRevision"/> stands. <see langword="null"/>, the default, for an emitter that does not
    /// report them: the composition then compares every copy each frame.</summary>
    IReadOnlyList<int>? MeshInstanceChanges => null;
    /// <summary>Gets a counter that moves whenever <see cref="MeshInstances"/> changes in a way
    /// <see cref="MeshInstanceChanges"/> does not name: another membership or order, or a row rewritten outside a
    /// pack. An emitter reporting changes must also advance this revision when its <see cref="MeshAssetSlots"/>
    /// change, since those slots decide which groups the copies draw.</summary>
    long MeshInstancesRevision => 0L;

    /// <summary>Emits this source's content into <paramref name="builder"/> — the shared program under construction.
    /// Every shape/instance this call declares belongs to the composed program; a takeover (a mode that replaces the
    /// rest of the scene, like the SDF debugger) is not composed alongside other emitters — the host swaps in an
    /// alternate emitter list for it instead (never expressed inside one emitter's <see cref="Emit"/>).</summary>
    /// <param name="builder">The shared program builder (earlier emitters in the list may already have added
    /// content — materials/instructions/instances accumulate across the whole composed list).</param>
    /// <param name="context">This call's context (see <see cref="SdfEmitContext"/>) — <see cref="SdfEmitContext.Probe"/>
    /// is true only for an offline diagnostic emission, which an emitter may answer with its largest legal form, and
    /// false for every composed frame.</param>
    void Emit(SdfProgramBuilder builder, in SdfEmitContext context);
    /// <summary>Returns whether this source's next emission derives nothing on the emitting thread that the source
    /// prepares as background work instead (a relieved creation's source tiles); otherwise starts preparing what it
    /// lacks, once, and answers <see langword="false"/>. Asked after <see cref="PrepareFrame"/>, on the capture's thread,
    /// whenever the composition is about to emit; while any source answers <see langword="false"/> the composition
    /// emits nothing and keeps the program it holds (<see cref="SdfCompositionFrameSource.PreparingWaiting"/>), so the
    /// frame never waits on that work. An offline capture does not ask: it derives what it emits on its own thread. The
    /// default, <see langword="true"/>, is correct for a source that prepares nothing.</summary>
    /// <returns>Whether the source's next emission is prepared.</returns>
    bool TryPrepareEmission() => true;

    /// <summary>Names this source's segments of the composed program (<see cref="SdfProgramSegments.Emit{TState}"/>),
    /// each a part of its content emitted alone and kept until the revision the source names for it moves. The host asks
    /// only when a revision component of the source moved (<see cref="WriteRevision"/>), and its segments stand
    /// otherwise; a segment the source held and does not name leaves the program. A segment's emission may run twice
    /// (at other material ids and instance ordinals), so it records nothing it cannot record again, and whatever the
    /// source keeps beside a segment (picks, draws, ranges of instances) it keeps for as long as the segment stands.
    /// The default names one segment, <see cref="Emit"/>'s whole content, emitted each time the host asks.</summary>
    /// <param name="segments">The composition's segments, open on this source.</param>
    /// <param name="context">This call's context, as <see cref="Emit"/> takes it.</param>
    void EmitSegments(SdfProgramSegments segments, in SdfEmitContext context) =>
        segments.Emit(
            emit: static (builder, state) => state.Emitter.Emit(builder: builder, context: in state.Context),
            key: 0L,
            revision: segments.PassSerial,
            state: (Emitter: this, Context: context)
        );

    /// <summary>Packs this frame's moved dynamic transforms into <paramref name="slots"/> — the shared table every
    /// emitter's slots live in, which keeps its contents across frames; write only rows of seats this emitter holds in
    /// <see cref="Seats"/>. The default no-op is correct for an emitter that takes no seat (there is nothing to pack).
    /// <para>
    /// When <see cref="SdfMovedTransforms.Everything"/> holds, the host has parked the whole table at
    /// <see cref="SdfEmitContext.ParkPosition"/> and the emitter packs every slot it uses. Otherwise the emitter packs
    /// only the owners (an avatar's leaf range, a stamp's root and shapes) whose inputs moved or that are still
    /// settling, settles each through <see cref="SdfMovedTransforms.Commit(int, int, bool, bool)"/> (writing its slots through <see cref="SdfMovedTransforms.Write"/>, or handing over their prior contents), and owes a
    /// vacated owner's parked range through <see cref="SdfMovedTransforms.Owe"/>. Every slot an owner leaves unused
    /// holds <see cref="SdfEmitContext.ParkPosition"/>, never a stale or zero transform: a parked slot must read as
    /// hidden, not as identity-posed geometry at the origin. The host parks the rows of every seat given back before any
    /// emitter packs (<see cref="SdfSlotSeats.ParkUnheld"/>).
    /// </para>
    /// <para>It is called every packed frame whatever seats the emitter holds, none included, so whatever an emitter
    /// derives from its slots (media riding them, cues, forms, the copies it reports) follows them as they empty.</para></summary>
    /// <param name="slots">The shared dynamic-transform table.</param>
    /// <param name="context">This call's context — supplies <see cref="SdfEmitContext.ParkPosition"/>.</param>
    /// <param name="moved">The frame's moved set, which every repacked or vacated owner reports to.</param>
    void PackDynamicTransforms(DynamicTransform[] slots, in SdfEmitContext context, SdfMovedTransforms moved) { }

    /// <summary>Gets the number of independent revision counters this emitter watches (0 = never changes, the default
    /// — a purely static emitter). Read once by the composition host to lay out its revision vector, so it must stay
    /// constant for the emitter's lifetime.
    /// <para>
    /// An emitter watching several counters declares several components, never their sum. A sum can cancel: not every
    /// counter in this codebase is monotonic (at least one is assigned from a server-supplied snapshot value and can
    /// move down), so one term rising by k while another falls by k leaves the total unchanged and the host holds a
    /// stale program. Keeping the counters apart makes that impossible by construction rather than by hoping every
    /// contributor only ever counts up.
    /// </para></summary>
    int RevisionComponentCount => 0;

    /// <summary>Writes this emitter's current revision counters into <paramref name="destination"/> — the host's own
    /// scratch, sliced to exactly <see cref="RevisionComponentCount"/> entries. The composed program rebuilds whenever
    /// any component differs from what this emitter reported when the held program was built, so bumping a counter on a
    /// state edit is how an emitter signals "my next <see cref="Emit"/> would produce different content".
    /// <para>
    /// Must write every entry of <paramref name="destination"/>: the host reuses one buffer across frames, so an unwritten
    /// entry silently carries last frame's value and can mask the very change this call exists to report. Called every
    /// frame on the render path — read counters, allocate nothing. The default no-op is correct for a
    /// <see cref="RevisionComponentCount"/>-0 emitter (the slice is empty).
    /// </para></summary>
    /// <param name="destination">The exactly-<see cref="RevisionComponentCount"/>-long span to fill.</param>
    void WriteRevision(Span<int> destination) { }

    /// <summary>Gets a value indicating whether this emitter owns its material palette: <see langword="true"/> tells
    /// the composition host to wrap this emitter's <see cref="Emit"/> call in a
    /// <see cref="SdfProgramBuilder.BeginMaterialScope"/> scope, so any positional material recolor it emits —
    /// <see cref="SdfProgramBuilder.WallpaperFold"/>/<see cref="SdfProgramBuilder.RepeatPolar"/> with a nonzero
    /// <c>materialStride</c> — can only ever reach materials this emitter itself registered via
    /// <see cref="SdfProgramBuilder.AddMaterial"/>, instead of leaving that to author discipline.
    /// <para>
    /// An emitter that authors a positional stride today must set this. An emitter whose palette is its own but that
    /// emits no stride yet may also set it, and should: the scope is inert without a stride (its clamp never runs, and
    /// the composed words are byte-identical to the unscoped build), so declaring ownership up front costs nothing and
    /// makes a stride grown later safe by construction rather than by remembering. Default <see langword="false"/>.
    /// </para></summary>
    bool OwnsMaterialScope => false;
    /// <summary>Gets whether everything this emitter emits is incidental to the world the composition draws: drawn there,
    /// but not placed by that world's own document, such as a neighbour's geometry projected across a seam. The
    /// composition records the program instances each such emitter's <see cref="Emit"/> declared
    /// (<see cref="SdfFrame.IncidentalInstances"/>), which a world's far product (<see cref="SdfFarProduct"/>) leaves
    /// out with every incidental copy and draw (<see cref="SdfMeshInstance.Incidental"/>,
    /// <see cref="SdfMeshDraw.Incidental"/>), which the emitter marks itself. It must stay constant for the emitter's
    /// lifetime. Default <see langword="false"/>.</summary>
    bool Incidental => false;
    /// <summary>Gets the mesh draws this emitter's current content carries (<see cref="SdfFrame.MeshDraws"/>): the draws
    /// its last live <see cref="Emit"/> fixed, and any its last <see cref="PackDynamicTransforms"/> posed. The host reads
    /// it after packing, every frame, and composes every emitter's draws in list order.
    /// <para>
    /// The host recomposes, and a residency's tables repack their mesh region, only when the list is a different one or
    /// <see cref="MeshDrawsRevision"/> moved, so an emitter may keep one list and rewrite it in place: it moves the
    /// revision whenever the content changes, and never while the host is reading it. The default, an empty list, is
    /// correct for an emitter that draws no mesh.
    /// </para></summary>
    IReadOnlyList<SdfMeshDraw> MeshDraws => [];
    /// <summary>Gets the slot runs this emitter's last <see cref="PackDynamicTransforms"/> found straddling a portal
    /// (<see cref="SdfSlotClip"/>), in absolute slots. The host reads it after packing, every frame. The default, an
    /// empty list, is correct for an emitter whose bodies never straddle one.</summary>
    IReadOnlyList<SdfSlotClip> SlotClips => [];
    /// <summary>Gets the form bands this emitter's last <see cref="PackDynamicTransforms"/> found sweeping its slots
    /// (<see cref="SdfFormBand"/>), in absolute slots. The host reads it after packing, every frame; the emitter hands a
    /// new list whenever a band changes and never rewrites one it handed. The default, an empty list, is correct for an
    /// emitter whose forms never change.</summary>
    IReadOnlyList<SdfFormBand> FormBands => [];
    /// <summary>Gets the revision of <see cref="MeshDraws"/>' content: moved whenever the emitter rewrote its list in
    /// place. An emitter that supplies a new list instead may leave it 0.</summary>
    long MeshDrawsRevision => 0;
    /// <summary>Gets the journal of the rows of <see cref="MeshDraws"/> that changed, or <see langword="null"/>, the
    /// default, for an emitter that keeps none, whose whole list the host composes again whenever its revision moves.</summary>
    Puck.Abstractions.Gpu.GpuRowChanges? MeshDrawChanges => null;
    /// <summary>Gets the journal endpoint captured with <see cref="MeshDraws"/>; zero for an emitter that keeps none.</summary>
    long MeshDrawChangesSerial => 0L;
    /// <summary>Gets the immutable host identity table for this emitter's latest emitted instances (program ordinals)
    /// and current mesh draws (emitter-local ordinals), or null when none are named. Reuse its reference while only
    /// poses change; replace it when identities or ordinal membership change.</summary>
    ISdfPickMap? PickMap => null;

}
