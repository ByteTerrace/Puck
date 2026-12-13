using System.Numerics;
using Puck.Abstractions;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>
/// The overworld's geometry, as one <see cref="ISdfSceneEmitter"/> composed by <see cref="SdfCompositionFrameSource"/>:
/// the diegetic screen slabs, the static placement stamps and the
/// creation-stamp pool (animated and body-attached rows), and the population's active avatars as leaf-level dynamic
/// instances. It owns what geometry
/// exists; <see cref="WorldFramePresenter"/> owns how a frame presents it (views, cameras, gizmos, audio).
/// </summary>
/// <remarks>Every slot the scene uses (an articulated registration's, a rigid template's, the guess layer's, a screen's)
/// is a seat of the stamp pool's seat space (<see cref="Seats"/>), which the composition seats its rigid copies' roots in
/// too. Every anchor resolves through the published slot mapping.</remarks>
public sealed class WorldSceneEmitter : ISdfSceneEmitter {
    // The static placements' palettes, reused across rebuilds (WorldPlacementStamper.EmitStatic).
    private readonly WorldStaticPalettes m_palettes = new();
    // The nets the static placements draw through, and the delegates EmitStatic and the frame's publication take, made once.
    private readonly WorldNetPresentation m_nets = new();

    private readonly Func<WorldPlacement, SdfDisplacement?> m_netDisplacement;
    private readonly WorldNetPresentation.NetReader m_netReader;
    private readonly WorldCreationInstances m_animator;
    // Boot-consumed authoring policy (WorldPlacementPolicyDefaults), captured once at construction: the initial
    // screen-slot reserve. Later policy edits change the next boot's reserve; live content grows the GPU buffers.
    private readonly int m_authoringHeadroomScreens;
    private readonly WorldClient m_client;
    private readonly WorldContinuum m_continuum;
    // The binder's boot-reserved derived-face slot count — the band the headroom screen scan must leave alone (the
    // binder registers it at boot from the same field, WorldFramePresenter.m_derivedFaceScreens).
    private readonly int m_derivedFaceScreens;
    // The probe's placement reservation, frozen at construction: the boot scoped stamps, and the boot per-shape
    // instances plus the authoring headroom.
    private readonly WorldTextCatalog m_text;

    // The CURRENT derived-face screen ROWS (creation faces derived from placements x creations) — threaded in from
    // WorldFramePresenter.ReconcileDelivery's ONE WorldPrototypeFacets.Derive call each delivery via ObserveDelivery,
    // NEVER re-derived here: the geometry this emitter composes and the binder's bound sources must read the SAME
    // set or a face's slab and its bound texture could disagree about which placement it belongs to. Seeded at
    // construction to the reserved-band PLACEHOLDER rows (WorldPrototypeFacets.ReservedFaceSlots — the identical
    // shape WorldBootComposition's own boot registration uses), so the ONE construction-time capacity probe (which
    // runs before any delivery can land — see SdfCompositionFrameSource's ctor) reserves program-word/instance
    // capacity for the derived band by construction, exactly like every other worst-case branch this type owns.
    // Always exactly m_derivedFaceScreens entries (Derive pads the reserved range with placeholders), so the word
    // cost this band contributes is IDENTICAL between the probe and every live build.
    private IReadOnlyList<WorldScreen> m_derivedFaceRows;
    // The seconds the nets' parting plays owe since the frame last prepared (WorldNetPresentation.StepPartings).
    private float m_netDeltaSeconds;

    // The bounded volumes the latest live build's static placements baked (WorldPlacementStamper.EmitStatic);
    // WorldFramePresenter.Dress composes them with the pool's per-frame volumes onto SdfFrame.Volumes.
    private readonly List<SdfVolume> m_staticVolumes = new(capacity: SdfProgramBuilder.MaxVolumes);
    private readonly List<object?> m_staticVolumeOwners = new(capacity: SdfProgramBuilder.MaxVolumes);

    // MeshDraws: the static draws each static rebuild replaces, then the pool's.
    private readonly WorldSceneMeshDraws m_meshDraws;

    private readonly WorldPickMapBuilder m_picks = new();

    /// <inheritdoc/>
    public ISdfPickMap? PickMap => m_picks.Snapshot(pool: m_animator.PickMeshTargets);

    private readonly WorldBodyStampCensus m_census;
    private readonly List<WorldCreationInstances.BodyStamp> m_presentedStamps = [];

    // The palette colors the live build baked, and a counter moved when a bound one moves in the state mirror.
    private readonly WorldBakedColors m_bakedColors;

    private int m_bakedColorRevision;

    // The screens a body carried at the last revision watch, one bit per screen index, and the counter that moves when
    // the set does: a carried screen draws no slab of its own, so picking it up or putting it down rebuilds the program.
    private ulong[] m_carriedScreens = [];
    // The words CarriedScreens fills, which become m_carriedScreens when they differ.
    private ulong[] m_carriedScratch = [];

    private int m_carriedRevision;
    private bool m_carriedEvaluated;

    private int m_carriedDefRevision = int.MinValue;

    private long m_carriedActiveRevision;
    private long m_carriedCarryRevision;

    private WorldScreen[] m_carryableScreens = [];

    private long m_staticVolumesRevision;

    private readonly WorldScreenSlots m_screenSlots;

    // The scene's own part of the program: its screens and its static placements, with everything kept beside them (the
    // static volumes, mesh draws and their picks), which it writes anew each time.
    private void EmitScene(SdfProgramBuilder builder, IReadOnlyList<WorldScreen> screens, IReadOnlyList<WorldScreen> derivedFaces, IReadOnlyList<WorldPlacement> placements, IReadOnlyList<WorldPrototype> creations) {
        var client = m_client;

        m_picks.ClearMeshes();
        // The diegetic screens: each a sampled ScreenSlab whose lit face samples its bound source (or shades as dark
        // glass when unbound). STATIC data — emitted every build (probe and live), so the
        // capacity floors cover them by construction (no probe-only branch). The sampled overload takes the explicit
        // world frame (Origin/Right/Up) baked into the surface table for UV mapping; the geometry rounded box is
        // placed by translating to its CENTER, which sits one HalfDepth behind the face along the face normal
        // (Right × Up). The material sentinel the overload assigns needs no palette entry.
        //
        // TWO SOURCES, ONE EMISSION PATH: `screens` (the document's declared rows, padded with authoring headroom)
        // and `derivedFaces` (the reserved-band rows a creation's own faces resolve to — see WorldPrototypeFacets;
        // WorldFramePresenter threads the SAME derived set here that it hands the screen binder, so the geometry a
        // derived face's slab occupies and the source the binder samples for it can never disagree about which
        // placement it belongs to). Both index ranges are disjoint by construction (WithAuthoringHeadroom skips the
        // reserved band), so emitting them back-to-back cannot double-declare a screen index.
        WorldStaticSceneEmit.Emit(
            builder: builder,
            slots: m_screenSlots,
            carried: CarriedRow,
            derivedFaces: derivedFaces,
            screens: screens
        );

        var meshDraws = new List<SdfMeshDraw>();

        m_staticVolumes.Clear();
        m_staticVolumeOwners.Clear();
        WorldPlacementStamper.EmitStatic(builder: builder, definition: client.PresentationDefinition, creations: creations,
            placements: placements, textCatalog: m_text.Catalog, tintFor: null, volumes: m_staticVolumes,
            meshDraws: meshDraws, colors: m_bakedColors, palettes: m_palettes, picks: m_picks, isolation: m_animator.Isolation, sharedAssets: m_animator.Rigid,
            displacementFor: m_netDisplacement, volumeOwners: m_staticVolumeOwners, jobs: m_animator.Jobs);
        m_staticVolumesRevision++;
        m_meshDraws.Static = meshDraws;
    }
    // The segment key of the scene's screens and static placements (EmitScene); the pool's keys are its own
    // (WorldCreationInstances.EmitSegments).
    private const long SceneSegment = -2L;
    // The revision components by what reads them (WriteRevision writes them in this order). The pool's forms alone move
    // the pool's and the forms': a form admitted, released or restyled, and a reconcile the forms asked for. The seat
    // routes, the placements' responses, the continuum's presentation and the rows the screens ride are read by the scene
    // segment alone. The holdings and the static templates are read by the rigid templates, and by the static placements,
    // which leave out what a template draws. Every other component (the definition, the baked colours, the isolation, the
    // carried screens) is read by every segment.
    private const int PoolComponent = 0;
    private const int RouteComponent = 1;
    private const int ResponseComponent = 3;
    private const int ContinuumComponent = (WorldClient.RevisionComponentCount + 1);
    private const int HoldingComponent = (WorldClient.RevisionComponentCount + 4);
    private const int TemplateComponent = (WorldClient.RevisionComponentCount + 5);
    private const int FormsComponent = (WorldClient.RevisionComponentCount + 6);
    private const int ScreenSlotsComponent = (WorldClient.RevisionComponentCount + 7);

    // The components WriteRevision last wrote and the ones the segments were last emitted from; the count of emissions
    // that read other inputs every segment reads than the one before, and of those that read other holdings or
    // templates; and the stamp of the scene segment.
    private readonly int[] m_writtenRevision = new int[(WorldClient.RevisionComponentCount + 8)];
    private readonly int[] m_emittedRevision = new int[(WorldClient.RevisionComponentCount + 8)];
    private int m_sceneRevision;
    private int m_templateRevision;
    private long m_sceneStamp;

    /// <inheritdoc/>
    /// <remarks>The scene's screens and static placements are one segment, each stamp-pool registration one, and the
    /// rigid catalogue's templates one, and each is emitted when a component it reads moved. A body's form coming, going
    /// or restyling emits that form's segment and nothing else. A placement's response, a seat's route or the continuum's
    /// presentation emits the static placements; a holding or a static template those and the rigid templates. The
    /// definition, the isolation, the baked colours and the carried screens are read by every segment, so each is emitted
    /// again.</remarks>
    public void EmitSegments(SdfProgramSegments segments, in SdfEmitContext context) {
        ArgumentNullException.ThrowIfNull(argument: segments);

        var everything = segments.Invalidated;
        var statics = false;
        var templates = false;

        for (var component = 0; (component < m_writtenRevision.Length); component++) {
            if (m_writtenRevision[component] == m_emittedRevision[component]) { continue; }
            switch (component) {
                case PoolComponent:
                case FormsComponent:
                    break;
                case RouteComponent:
                case ResponseComponent:
                case ContinuumComponent:
                case ScreenSlotsComponent:
                    statics = true;
                    break;
                case HoldingComponent:
                case TemplateComponent:
                    statics = true;
                    templates = true;
                    break;
                default:
                    everything = true;
                    break;
            }
        }
        m_writtenRevision.AsSpan().CopyTo(destination: m_emittedRevision);
        if (everything) {
            m_sceneRevision++;
            m_picks.Clear();
            m_bakedColors.Begin();
        }
        if (templates) { m_templateRevision++; }
        var definition = m_client.PresentationDefinition;
        if (everything || statics) {
            m_sceneStamp++;
        }
        _ = segments.Emit(
            emit: static (builder, state) => state.Emitter.EmitScene(builder: builder, creations: state.Definition.Creations, derivedFaces: state.Emitter.m_derivedFaceRows,
                placements: state.Definition.Placements, screens: state.Definition.ScreenFrames),
            key: SceneSegment,
            revision: m_sceneStamp,
            state: (Emitter: this, Definition: definition)
        );
        m_animator.EmitSegments(
            colors: m_bakedColors,
            picks: m_picks,
            scene: m_sceneRevision,
            screens: definition.ScreenFrames,
            segments: segments,
            templates: m_templateRevision,
            textCatalog: m_text.Catalog
        );
    }
    // A seat presented elsewhere (WorldContinuum.PresentedElsewhere) is drawn by the scene of the world it is presented
    // in, never at foreign coordinates in this one.
    private bool IsPresentedElsewhere(int index) => (
        (((uint)index) < WorldBodiesLimits.LocalSeatCount) &&
        m_client.Roster.IsJoined(slot: index) &&
        (m_continuum.PresentedElsewhere(slot: index) is not null)
    );

    // The boot screens padded with headroom slabs at free engine indices (bounded by the engine surface ceiling), so a
    // runtime UpsertScreen of a NEW index fits the probed envelope. BOOT-CONSUMED: reads the frozen
    // m_authoringHeadroomScreens field.
    //
    // FREE means neither authored NOR reserved: the derived-face band belongs to the binder's boot-reserved
    // placeholders, which no authored screen may claim either (WorldDefinitionValidator refuses one, through the SAME
    // WorldPrototypeFacets.IsReservedFaceIndex test). A first-fit scan that knew only the authored set would, with
    // enough authored screens, hand a headroom slab an index the derived-face registration also uses. There is no
    // narrowing fallback: a headroom count the free indices cannot satisfy is a document the boot envelope cannot
    // honour. Silently reserving fewer slots would misrepresent the authored policy; buffer growth cannot add screen
    // indices beyond the engine's screen-surface limit.
    /// <inheritdoc/>
    /// <remarks>The stamp pool's static templates (<see cref="WorldCreationInstances.TryPrepareStatic"/>).</remarks>
    public bool TryPrepareEmission() => m_animator.TryPrepareStatic(textCatalog: m_text.Catalog);
    /// <inheritdoc/>
    public void Emit(SdfProgramBuilder builder, in SdfEmitContext context) {
        ArgumentNullException.ThrowIfNull(argument: builder);

        // A live rebuild. The stamp pool reconciles FIRST on every rebuild (a definition delivery OR a population/look
        // change): animated placements root statically, attached ones root on their target body; the creation-stamp bodies (inhabitants + crowd creation-looks)
        // root on live body poses, so the set follows the active-entity/look census, not just the document.
        var definition = m_client.PresentationDefinition;

        m_bakedColors.Begin();
        m_picks.Clear();
        EmitScene(
            builder: builder,
            screens: definition.ScreenFrames,
            derivedFaces: m_derivedFaceRows,
            placements: definition.Placements,
            creations: definition.Creations
        );
        m_animator.Emit(
            builder: builder,
            colors: m_bakedColors,
            picks: m_picks,
            textCatalog: m_text.Catalog,
            screens: definition.ScreenFrames
        );
    }

    private readonly int[] m_preparedRevision = new int[WorldClient.RevisionComponentCount];

    private bool m_prepared;

    private int m_preparedPresentation = -1;

    private int m_preparedCode;
    private IReadOnlyDictionary<string, CompiledPlacementFrame>? m_preparedFrames;

    public void PrepareFrame() {
        Span<long> marks = stackalloc long[(PrepareSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_screenSlots.Reconcile(declared: m_client.PresentationDefinition.ScreenFrames, derived: m_derivedFaceRows);
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        PrepareRegistrations();
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        var definition = m_client.PresentationDefinition;
        var fallbackViewer = (m_client.StateMirror.ViewPoint ?? ((definition.SpawnPoints is { Count: > 0 } spawns) ? spawns[0].Position.Value : Vector3.Zero));

        m_animator.Rigid.UpdateScatter(definition: definition, fallbackViewer: fallbackViewer, jobs: m_animator.Jobs, mirror: m_client.StateMirror);
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_animator.Rigid.PreparePreviews();
        m_animator.PrepareGuess(source: m_client);
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_nets.Publish(definition: m_client.PresentationDefinition, read: m_netReader);
        m_nets.StepPartings(deltaSeconds: m_netDeltaSeconds, mirror: m_client.StateMirror);
        m_netDeltaSeconds = 0f;
        marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: PrepareSteps, source: "Puck.World.Client", tag: "[world.scene] long prepare");
    }

    // The steps a long preparation's diagnostic line names, in the order PrepareFrame runs them.
    private static readonly string[] PrepareSteps = ["screens", "registrations", "scatter", "previews", "nets"];
    // The steps a long reconcile's diagnostic line names, in the order ReconcileStamps runs them, and a long reconcile of
    // named bodies', in the order ReconcileNamedBodies runs them.
    private static readonly string[] ReconcileSteps = ["census", "static", "animator"];
    private static readonly string[] BodySteps = ["census", "bodies"];

    internal void NoteScatterViewers(ReadOnlySpan<Vector3> viewers) => m_animator.Rigid.NoteScatterViewers(viewers: viewers);
    // The previews the seats' views show from the next frame on, and the root slot a seat's preview was last seated at
    // (WorldRigidAssets.SetPreviews, WorldRigidAssets.PreviewSlot).
    internal void NotePreviews(ReadOnlySpan<WorldPreviewCopy> previews) => m_animator.Rigid.SetPreviews(previews: previews);
    internal int PreviewSlot(int seat) => m_animator.Rigid.PreviewSlot(seat: seat);

    // The preview assets the latest reconcile admitted (WorldRigidAssets.PreviewAssetsVersion).
    private long m_preparedPreviews;

    // What moved since the last reconcile decides how much it visits. The document's components (the definition, its
    // frames, a placement's response, the code, a preview's template, the overlays) reconcile everything. The bodies'
    // components (the roster, the authority's declared set, the census's scales, cases and preparations, the forms' drawn
    // state, the continuum's presentation) reconcile only the bodies the journals name (ReconcileNamedBodies). Holdings
    // alone move the copies that present them.
    private void PrepareRegistrations() {
        Span<int> revision = stackalloc int[WorldClient.RevisionComponentCount];

        m_client.WriteRevision(destination: revision);
        // Read every frame: it also wakes the forms whose drawn flag the bake moved.
        m_formsBodies.Clear();
        var formsMoved = m_animator.TryTakeFormsMove(bodies: m_formsBodies);

        if (formsMoved) { m_formsRevision++; }
        // Read every frame, so each move it finds is named to the reconcile that answers it.
        var censusMoved = m_census.TryTakeMove();
        var frames = m_client.PresentationDefinition.PlacementFrames;
        var firstPrepare = !m_prepared;
        var framesMoved = !ReferenceEquals(objA: frames, objB: m_preparedFrames);
        var presentationMoved = (revision[2] != m_preparedRevision[2]);
        var responseMoved = (revision[3] != m_preparedRevision[3]);
        var codeMoved = (m_preparedCode != Puck.Abstractions.CodeRevision.Current);
        var overlaysMoved = (m_preparedOverlays != m_overlaysRevision);
        // A preview of a creation with no template yet reconciles the stamps, which admits it.
        var previewsMoved = (m_preparedPreviews != m_animator.Rigid.PreviewAssetsVersion);
        var definitionMoved = (firstPrepare || framesMoved || presentationMoved || responseMoved || codeMoved || overlaysMoved || previewsMoved);
        var seatsMoved = ((revision[0] != m_preparedRevision[0]) || (m_preparedPresentation != m_continuum.PresentationRevision));
        // The appearance journal names a body whose activity moved with the disclosure alone, which moves no revision.
        var appearance = m_client.AppearanceChangesSerial;
        var bodiesMoved = (formsMoved || censusMoved || seatsMoved || (revision[1] != m_preparedRevision[1]) || (appearance != m_preparedAppearance));

        m_preparedAppearance = appearance;
        var holdingMoved = (m_preparedHolding != m_client.HoldingRevision);

        if (!definitionMoved && !bodiesMoved && !holdingMoved) { return; }
        revision.CopyTo(destination: m_preparedRevision);
        m_preparedFrames = frames;
        m_prepared = true;
        m_preparedHolding = m_client.HoldingRevision;
        m_preparedOverlays = m_overlaysRevision;
        m_preparedPresentation = m_continuum.PresentationRevision;
        m_preparedCode = Puck.Abstractions.CodeRevision.Current;
        m_preparedPreviews = m_animator.Rigid.PreviewAssetsVersion;
        // What makes this a whole reconcile, which its long line names: the first document component that moved, in the
        // order they are compared, else holdings the rigid catalog cannot present alone, else bodies the census cannot
        // name. A delivery that moved holdings alone, on rows the rigid catalog copies, moves those copies and nothing else.
        var cause = (!definitionMoved ? null : firstPrepare ? "first" : framesMoved ? "frames" : presentationMoved ? "presentation"
            : responseMoved ? "response" : codeMoved ? "code" : overlaysMoved ? "overlays" : "previews");

        // Overlays reach the static copies alone (WorldRigidAssets.PresentOverlays), so a change of them and of no other
        // document component reconciles those copies and leaves the bodies and the pool's registrations standing.
        if ((cause == "overlays") && !previewsMoved) {
            m_animator.Rigid.PresentOverlays(definition: m_client.PresentationDefinition, overlays: PresentedOverlays());
            WorldCreationWork.ProcessWork.Count(kind: WorldCreationWork.ReconcilesOverlays);
            cause = null;
        }
        if ((cause is null) && holdingMoved && !m_animator.Rigid.TryPresentHoldingsAlone(definition: m_client.PresentationDefinition)) { cause = "holdings"; }
        if ((cause is null) && bodiesMoved && !ReconcileNamedBodies(seats: seatsMoved)) { cause = "bodies-unnamed"; }
        if (cause is not null) {
            ReconcileStamps(cause: cause);
            m_animator.Rigid.PresentHoldings(placements: m_client.PresentationDefinition.Placements);
        }
    }

    // The bodies whose forms the pool asked to reconcile this frame, the bodies a reconcile of named bodies names, and the
    // changes it hands the pool.
    private readonly List<int> m_formsBodies = [];
    private readonly List<int> m_namedBodies = [];
    // The appearance journal's serial the latest preparation read.
    private long m_preparedAppearance;
    private readonly List<WorldCreationInstances.BodyChange> m_bodyChanges = [];

    // Reconciles only the bodies something named: those the census refreshed to another stamp, those whose forms the pool
    // asked for, and the local seats when the roster or the continuum's presentation moved (a seat presented elsewhere is
    // drawn there, not here). Returns false, having read nothing, when the census cannot name its bodies; the caller then
    // reconciles every body.
    private bool ReconcileNamedBodies(bool seats) {
        Span<long> marks = stackalloc long[(BodySteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_namedBodies.Clear();
        if (!m_census.TryRefreshChanged(changed: m_namedBodies, source: m_client)) { return false; }
        m_animator.CountReconcile(amount: m_census.BodiesRead, kind: WorldCreationWork.ReconciledBodies);
        m_namedBodies.AddRange(collection: m_formsBodies);
        if (seats) {
            for (var seat = 0; (seat < WorldBodiesLimits.LocalSeatCount); seat++) { m_namedBodies.Add(item: seat); }
        }
        m_namedBodies.Sort();
        m_bodyChanges.Clear();
        for (var at = 0; (at < m_namedBodies.Count); at++) {
            var body = m_namedBodies[at];

            if ((at > 0) && (m_namedBodies[(at - 1)] == body)) { continue; }
            m_bodyChanges.Add(item: new WorldCreationInstances.BodyChange(Body: body, Stamp: (IsPresentedElsewhere(index: body) ? null : m_census.StampOf(body: body))));
        }
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();

        var definition = m_client.PresentationDefinition;

        m_animator.ReconcileBodies(
            changes: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_bodyChanges),
            creations: definition.Creations,
            dynamics: definition.Dynamics,
            looks: definition.Looks,
            lookAssignment: definition.LookAssignment
        );
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: BodySteps, source: "Puck.World.Client", tag: "[world.scene] long body reconcile", countName: "bodies", count: m_bodyChanges.Count);
        return true;
    }

    // The holding revision the latest reconcile read (WorldClient.HoldingRevision).
    private int m_preparedHolding;
    // One more each time the stamp pool asked for its bodies' forms to be reconciled (WorldCreationInstances.TryTakeFormsMove).
    private int m_formsRevision;

    // The audience overlays the static copies place (SetAudienceOverlays), their revision, and the revision the latest
    // reconcile read.
    private WorldAudienceOverlay[] m_overlays = [];

    private int m_overlaysRevision;
    private int m_preparedOverlays;

    /// <summary>Sets the audiences the world's own scene draws beside its own viewers (<see cref="WorldAudienceOverlay"/>):
    /// the next frame's reconcile places each overlay's varying placements as copies drawn for its audience alone. A list
    /// equal to the current one, audience by audience and document by instance, changes nothing.</summary>
    /// <param name="overlays">The overlays, each audience once.</param>
    /// <exception cref="ArgumentNullException"><paramref name="overlays"/> is <see langword="null"/>.</exception>
    public void SetAudienceOverlays(IReadOnlyList<WorldAudienceOverlay> overlays) {
        ArgumentNullException.ThrowIfNull(argument: overlays);

        if (overlays.Count == m_overlays.Length) {
            var same = true;

            for (var index = 0; (same && (index < overlays.Count)); index++) {
                same = ((overlays[index].Audience == m_overlays[index].Audience) && ReferenceEquals(objA: overlays[index].Definition, objB: m_overlays[index].Definition));
            }
            if (same) { return; }
        }
        m_overlays = [.. overlays];
        m_overlaysRevision++;
    }
    /// <summary>Gets whether a copy the scene placed is drawn for a view audience (<see cref="WorldRigidAssets.CarriesAudience"/>).</summary>
    /// <param name="viewAudience">The view audience, one or more.</param>
    /// <returns>Whether a copy carries it.</returns>
    public bool CarriesAudience(byte viewAudience) => m_animator.Rigid.CarriesAudience(viewAudience: viewAudience);

    // The audience overlays with each document in the presentation's frames, as the static copies place them.
    private WorldAudienceOverlay[] PresentedOverlays() => ((m_overlays.Length == 0)
        ? m_overlays
        : Array.ConvertAll(array: m_overlays, converter: overlay => overlay with { Definition = m_client.PresentationFrames.Of(document: overlay.Definition) }));

    // Reconciles every placement, body and registration; a scene being built before its first frame prepares what its
    // bodies wear on the calling thread (WorldBodyStampCensus.Refresh), so its capacity probe sees them. The cause names
    // what moved, for a long reconcile's line.
    private void ReconcileStamps(bool prepareNow = false, string cause = "build") {
        var definition = m_client.PresentationDefinition;
        Span<long> marks = stackalloc long[(ReconcileSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_census.Refresh(prepareNow: prepareNow, source: m_client);
        m_animator.CountReconcile(amount: m_census.BodiesRead, kind: WorldCreationWork.ReconciledBodies);
        m_presentedStamps.Clear();
        foreach (var stamp in m_census.Stamps) {
            if (!IsPresentedElsewhere(index: stamp.BodyIndex)) {
                m_presentedStamps.Add(item: stamp);
            }
        }
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_animator.Rigid.ReconcileStatic(definition, definition.Placements, riding: true, overlays: PresentedOverlays());
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_animator.Reconcile(
            placementFrames: definition.PlacementFrames,
            looks: definition.Looks,
            placements: definition.Placements,
            creations: definition.Creations,
            dynamics: definition.Dynamics,
            bodyStamps: m_presentedStamps,
            lookAssignment: definition.LookAssignment
        );
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: ReconcileSteps, source: "Puck.World.Client", tag: "[world.scene] long reconcile", countName: "placements", count: definition.Placements.Count, cause: cause);
    }

    public IReadOnlyList<int> MeshAssetSlots => m_animator.Rigid.Slots;
    public IReadOnlyList<SdfMeshInstance> MeshInstances => m_animator.Rigid.Copies;
    /// <inheritdoc/>
    public int MeshPreviewCount => m_animator.Rigid.PreviewCount;
    /// <inheritdoc/>
    public IReadOnlyList<SdfMeshTemplateRange> MeshTemplateRanges => m_animator.Rigid.TemplateRanges;
    /// <inheritdoc/>
    public IReadOnlyList<SdfMeshFormRange> MeshForms => m_animator.MeshForms;
    /// <inheritdoc/>
    public IReadOnlyList<int> MeshInstanceChanges => m_animator.Rigid.ChangedCopies;
    /// <inheritdoc/>
    public long MeshInstancesRevision => m_animator.Rigid.CopiesRevision;

    /// <summary>Re-points this emitter's derived-face screen rows at the same set <see cref="WorldFramePresenter"/>
    /// just derived and handed the screen binder — never re-derived here (see <see cref="WorldPrototypeFacets.Derive"/>'s
    /// one call site), so the slab geometry this emitter composes and the binder's bound sources can never disagree
    /// about which face belongs to which placement. Call at the delivery boundary (a definition-revision move).</summary>
    /// <param name="definition">The delivered definition.</param>
    /// <param name="derivedFaces">This delivery's derived-face screen rows — always exactly
    /// <see cref="WorldDefinition.DerivedFaceScreens"/> entries (<see cref="WorldPrototypeFacets.Derive"/> pads the reserved range
    /// with placeholders), composed alongside <paramref name="definition"/>'s own declared screens on every
    /// subsequent rebuild until the next delivery.</param>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="derivedFaces"/> is
    /// <see langword="null"/>.</exception>
    public void ObserveDelivery(WorldDefinition definition, IReadOnlyList<WorldScreen> derivedFaces) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: derivedFaces);

        m_derivedFaceRows = derivedFaces;
    }
    /// <inheritdoc/>
    public void PackDynamicTransforms(DynamicTransform[] slots, in SdfEmitContext context, SdfMovedTransforms moved) {
        m_screenSlots.Pack(m_client.PresentationDefinition.PlacementFrames, slots, moved);
        m_animator.PresentCues(feed: m_client.CueFrames, source: m_client);
        m_animator.PackTransforms(
            transforms: slots,
            client: m_client,
            moved: moved,
            parkPosition: context.ParkPosition
        );
    }
    /// <summary>Accumulates presented time for net partings.</summary>
    /// <param name="deltaSeconds">Seconds advanced since the previous produced frame.</param>
    public void Tick(float deltaSeconds) {
        m_netDeltaSeconds += deltaSeconds;
    }
    /// <summary>Writes the independent revisions of inputs that change the composed scene.</summary>
    /// <param name="destination">The exactly-<see cref="RevisionComponentCount"/>-long span to fill.</param>
    public void WriteRevision(Span<int> destination) {
        m_client.WriteRevision(destination: destination[..WorldClient.RevisionComponentCount]);
        // What the pool's body forms emit, which a switch between forms the pool keeps leaves standing.
        destination[0] = m_animator.EmissionRevision;
        destination[1] = m_continuum.Revision;

        if (m_bakedColors.TryTakeMove()) {
            m_bakedColorRevision++;
        }

        destination[WorldClient.RevisionComponentCount] = m_bakedColorRevision;

        destination[(WorldClient.RevisionComponentCount + 1)] = m_continuum.PresentationRevision;
        destination[(WorldClient.RevisionComponentCount + 2)] = m_animator.Isolation.Revision;

        var defRevision = m_client.PresentationRevision;
        var activeRevision = m_client.ActiveRevision;
        var carryRevision = m_animator.CarryRevision;

        if (!m_carriedEvaluated || (defRevision != m_carriedDefRevision) || (activeRevision != m_carriedActiveRevision) || (carryRevision != m_carriedCarryRevision)) {
            if (defRevision != m_carriedDefRevision) {
                RefreshCarryableScreens();
            }

            m_carriedEvaluated = true;
            m_carriedDefRevision = defRevision;
            m_carriedActiveRevision = activeRevision;
            m_carriedCarryRevision = carryRevision;

            var carried = CarriedScreens();

            if (!carried.AsSpan().SequenceEqual(other: m_carriedScreens)) {
                (m_carriedScreens, m_carriedScratch) = (carried, m_carriedScreens);
                m_carriedRevision++;
            }
        }

        destination[(WorldClient.RevisionComponentCount + 3)] = m_carriedRevision;
        destination[(WorldClient.RevisionComponentCount + 4)] = m_animator.Rigid.HoldingComposeRevision;
        destination[(WorldClient.RevisionComponentCount + 5)] = m_animator.Rigid.StaticTemplateRevision;
        destination[(WorldClient.RevisionComponentCount + 6)] = m_formsRevision;
        destination[ScreenSlotsComponent] = m_screenSlots.Revision;
        destination[..m_writtenRevision.Length].CopyTo(destination: m_writtenRevision);
    }

    private void RefreshCarryableScreens() {
        var screens = m_client.PresentationDefinition.Screens;
        var count = 0;

        for (var row = 0; (row < screens.Count); row++) {
            var screen = screens[row];

            if (screen.Carry is not null) {
                count++;
            }
        }

        if (count == 0) {
            m_carryableScreens = [];

            return;
        }

        var carryable = new WorldScreen[count];
        var write = 0;

        for (var row = 0; (row < screens.Count); row++) {
            var screen = screens[row];

            if (screen.Carry is not null) {
                carryable[write++] = screen;
            }
        }

        m_carryableScreens = carryable;
    }
    // The carryable screens a body carries this frame, one bit per carryable row (WorldCreationInstances.IsCarriedScreen),
    // a word of bits each 64 rows (BitWords).
    private ulong[] CarriedScreens() {
        var screens = m_carryableScreens;
        var words = BitWords.WordsFor(members: screens.Length);
        var carried = ((m_carriedScratch.Length == words) ? m_carriedScratch : (m_carriedScratch = new ulong[words]));

        Array.Clear(array: carried);
        for (var row = 0; (row < screens.Length); row++) {
            if (m_animator.IsCarriedScreen(
                client: m_client,
                screen: screens[row]
            )) {
                BitWords.Add(index: row, words: carried);
            }
        }
        return carried;
    }
    // A screen the latest revision found carried, at the frame its carrier holds it now; null for any other, which draws
    // its own slab.
    private WorldScreen? CarriedRow(WorldScreen screen) => (((Array.IndexOf(array: m_carryableScreens, value: screen) is var row and >= 0) &&
        BitWords.Contains(index: row, words: m_carriedScreens) &&
        m_animator.TryCarriedScreen(
            carried: out var held,
            client: m_client,
            screen: screen
        ))
        ? held
        : null);

    /// <summary>Initializes a new instance of the <see cref="WorldSceneEmitter"/> class over the boot definition,
    /// freezing the screen headroom and the placement reservation the probe branch reserves.</summary>
    /// <param name="client">The snapshot-fed entity view every pose, color, look, and active flag is read from.</param>
    /// <param name="animator">The creation-stamp pool (animated placements, attached placements, body-rooted stamps).</param>
    /// <param name="continuum">The authority presenting each locally followed traveller.</param>
    /// <param name="text">The world-relative font catalog used by creation text runs.</param>
    /// <param name="envelope">The boot scene's envelope, whose headroom the probe reserves, or <see langword="null"/>
    /// for one counted from the client's boot definition.</param>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    public WorldSceneEmitter(WorldClient client, WorldCreationInstances animator, WorldContinuum continuum, WorldTextCatalog text, WorldSceneEnvelope? envelope = null) {
        ArgumentNullException.ThrowIfNull(argument: client);
        ArgumentNullException.ThrowIfNull(argument: animator);
        ArgumentNullException.ThrowIfNull(argument: continuum);
        ArgumentNullException.ThrowIfNull(argument: text);

        m_client = client;
        m_netDisplacement = placement => m_nets.DisplacementFor(definition: m_client.PresentationDefinition, placement: placement);
        m_netReader = m_client.NetOffsets;
        m_bakedColors = new WorldBakedColors(mirror: client.StateMirror);
        m_continuum = continuum;
        m_animator = animator;
        m_census = new WorldBodyStampCensus(jobs: animator.Jobs);
        m_screenSlots = new WorldScreenSlots(seats: animator.Seats);
        m_meshDraws = new WorldSceneMeshDraws(pool: animator);
        m_text = text;

        var definition = client.PresentationDefinition;

        envelope ??= new WorldSceneEnvelope(boot: definition);

        m_authoringHeadroomScreens = envelope.HeadroomScreens;
        m_derivedFaceScreens = definition.DerivedFaceScreens;
        // Placeholder rows until the first delivery calls ObserveDelivery with the real derived faces — matters only
        // for the construction-time capacity probe (SdfCompositionFrameSource's ctor runs it synchronously, before
        // WorldFramePresenter can ever reconcile a delivery), so the probe reserves this band's word/instance cost even
        // though no delivery has landed yet.
        m_derivedFaceRows = WorldPrototypeFacets.ReservedFaceSlots(
            derivedFaceBase: WorldPlacementPolicy.DerivedFaceBase(definition: definition),
            derivedFaceScreens: m_derivedFaceScreens
        );

        m_screenSlots.Reconcile(declared: definition.ScreenFrames, derived: m_derivedFaceRows);
        // The capacity probe sees the same registered stamps as the live emitter; latch what this reconcile read so the
        // first frame does not reconcile an unchanged boot document a second time.
        m_client.WriteRevision(destination: m_preparedRevision);
        _ = m_animator.TryTakeFormsMove();
        _ = m_census.TryTakeMove();
        m_preparedFrames = definition.PlacementFrames;
        m_prepared = true;
        m_preparedHolding = m_client.HoldingRevision;
        m_preparedOverlays = m_overlaysRevision;
        m_preparedPresentation = m_continuum.PresentationRevision;
        m_preparedCode = Puck.Abstractions.CodeRevision.Current;
        m_preparedPreviews = m_animator.Rigid.PreviewAssetsVersion;
        ReconcileStamps(prepareNow: true);
        m_animator.Rigid.PresentHoldings(placements: definition.Placements);
    }

    /// <inheritdoc/>
    /// <remarks>The stamp pool's (<see cref="WorldCreationInstances.Seats"/>), which the scene's screens take their rows
    /// from too.</remarks>
    public SdfSlotSeats Seats => m_animator.Seats;
    /// <summary>Always <see langword="true"/>: this emitter's material palette is its own. Sole tenancy makes this
    /// true; the scope makes it structural, so a positional stride this
    /// scene grows later (a wallpaper fold or polar repeat over a sculpted creation) can only ever recolor materials
    /// this emitter itself registered. The scene emits no positional stride today, so the clamp is inert and the
    /// composed words are byte-identical to the unscoped build.</summary>
    public bool OwnsMaterialScope => true;
    /// <inheritdoc/>
    public int RevisionComponentCount => (WorldClient.RevisionComponentCount + 8);
    /// <summary>Gets the bounded volumes the latest live build's static placements baked into world space.</summary>
    public IReadOnlyList<SdfVolume> StaticVolumes => m_staticVolumes;
    /// <summary>Gets the placement each of <see cref="StaticVolumes"/> stands for, index for index.</summary>
    public IReadOnlyList<object?> StaticVolumeOwners => m_staticVolumeOwners;
    /// <summary>Gets a monotonic revision bumped whenever <see cref="StaticVolumes"/> is rebuilt.</summary>
    public long StaticVolumesRevision => m_staticVolumesRevision;
    /// <inheritdoc/>
    /// <remarks>One draw per static placement instance of a prototype that carries a mesh, from the last static
    /// rebuild, then the stamp pool's (<see cref="WorldCreationInstances.MeshDraws"/>): an animated, inhabited or attached
    /// stamp's mesh at its root this frame. Recomposed only when the static list is a new one or the pool rewrote its own.</remarks>
    public IReadOnlyList<SdfMeshDraw> MeshDraws => m_meshDraws.Draws;
    /// <inheritdoc/>
    public IReadOnlyList<SdfSlotClip> SlotClips => m_animator.SlotClips;
    /// <inheritdoc/>
    /// <remarks>The stamp pool's and its rigid copies' bands (<see cref="WorldCreationInstances.FormBands"/>), then the nets'
    /// partings (<see cref="WorldNetPresentation.FormBands"/>), joined into a new list only when either moved.</remarks>
    public IReadOnlyList<SdfFormBand> FormBands {
        get {
            var pool = m_animator.FormBands;
            var nets = m_nets.FormBands;

            if (nets.Count == 0) { return pool; }
            if (pool.Count == 0) { return nets; }
            if (!ReferenceEquals(objA: pool, objB: m_joinedPoolBands) || !ReferenceEquals(objA: nets, objB: m_joinedNetBands)) {
                var joined = (ReferenceEquals(objA: m_joinedBands, objB: m_joinedBandsA) ? m_joinedBandsB : m_joinedBandsA);

                joined.Clear();
                for (var index = 0; (index < pool.Count); index++) { joined.Add(item: pool[index]); }
                for (var index = 0; (index < nets.Count); index++) { joined.Add(item: nets[index]); }
                if ((m_joinedBands is not List<SdfFormBand> current) || !System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: current).SequenceEqual(other: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: joined))) {
                    m_joinedBands = joined;
                }
                m_joinedPoolBands = pool;
                m_joinedNetBands = nets;
            }
            return m_joinedBands;
        }
    }

    private readonly List<SdfFormBand> m_joinedBandsA = [];
    private readonly List<SdfFormBand> m_joinedBandsB = [];
    private IReadOnlyList<SdfFormBand> m_joinedBands = [];

    private IReadOnlyList<SdfFormBand>? m_joinedPoolBands;
    private IReadOnlyList<SdfFormBand>? m_joinedNetBands;

    /// <inheritdoc/>
    public long MeshDrawsRevision => m_meshDraws.Revision;
    /// <inheritdoc/>
    public Puck.Abstractions.Gpu.GpuRowChanges? MeshDrawChanges => m_meshDraws.Changes;
    /// <inheritdoc/>
    public long MeshDrawChangesSerial => m_meshDraws.Serial;
}
