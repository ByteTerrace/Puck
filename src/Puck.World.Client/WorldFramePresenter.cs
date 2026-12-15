using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Overlays;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.World.Server;

namespace Puck.World.Client;

/// <summary>
/// The client's per-frame source: the engine-facing half of the overworld's presentation. It composes exactly one
/// content source — <see cref="WorldSceneEmitter"/>, the room's geometry — through
/// <see cref="SdfCompositionFrameSource"/>, and DRESSES the program that host hands back
/// (<see cref="ISdfFrameDresser"/>): the four local seats' chased over-the-shoulder viewports (fullscreen →
/// side-by-side → big-top/two-bottom → 2×2 quad as players join), the named authored cameras, the authored
/// <c>markers</c> section's projected chips, the audio listener/emitter snapshot, and the frame's render-quality
/// flags. When no local seat is
/// active (every seat departed via a portal/transfer with none yet rejoined) it presents ONE fixed spectator view
/// instead of zero — an interim safety net, not a designed spectator mode (see <c>Dress</c>'s tail remarks).
/// </summary>
/// <remarks>
/// <para>
/// The split is content versus presentation: the emitter owns WHAT geometry exists (and with it the capacity probe,
/// candidate admission, and the rebuild revision), this type owns HOW a frame presents it. It keeps its
/// <see cref="ISdfFrameSource"/> face so the engine seam does not move.
/// </para>
/// <para>
/// A rebuild happens when any composed revision COMPONENT moves — the composition host's own componentwise predicate
/// over the emitter's <see cref="WorldSceneEmitter.WriteRevision"/>. This type contributes the DELIVERY side of that: it reconciles the screen
/// binder, the seat rigs, and the shimmer baseline whenever the definition revision moves, before the host captures.
/// </para>
/// </remarks>
public sealed partial class WorldFramePresenter : ISdfFrameSource, ISdfFrameDresser, IDisposable {
    // The adjacency render half — neighbour solids and delivered bodies composed through the same isometry contact
    // and handoff use, with remote avatar transforms in its own frozen slot range.
    private readonly WorldAdjacencySceneEmitter m_adjacencies;
    // The per-seat perception anchor: every seat-relative derivation in this type (the camera anchor pose, the
    // seat-join cue site) resolves its body index through it — one resolution point, so a possession anchor swap
    // moves every derivation together.
    private readonly WorldPerceptionAnchor m_anchor;
    // The boot world's presentation query field, published as m_client.StaticField.
    private readonly WorldPresentationField m_presentationField;
    private readonly WorldCreationInstances m_animator;
    // The audio director: its emitter derivation reconciles at the delivery boundary (AFTER the screen binder —
    // the chiasmus ordering, speakers consume screen slots) and its snapshot publishes at the end of every dress.
    private readonly IWorldAudioFrameFeed m_audio;
    // The binder that owns the diegetic screens' CPU-fed GPU sources. The scene and the screens are
    // read LIVE from the client's delivered definition each rebuild, so a mutation's new geometry lands on the next
    // program rebuild; the binder's runtime source machinery is reconciled when the definition revision moves.
    private readonly IWorldScreenPresenter m_binder;
    private readonly WorldClient m_client;
    private readonly SdfCompositionFrameSource m_composed;
    // Names the deliveries of the client each of the composition's frames was composed from: the authority's own
    // fan-out, so the span is the unspanned one and only the ticks move.
    private readonly WorldFrameStamper m_stamper;
    // The window composer (layout selection + eased transitions; a shared singleton the world.view.state read also
    // observes), the group-anchor resolver (smoothed centroids for establishing shots), and the shared live
    // composition-override store (view.override layout/view.override camera). All presentation-only.
    private readonly WorldViewComposer m_composer;
    private readonly WorldCompositionState m_composition;
    // The continuum maps every routed authority pose into this frame. The ordinary seat viewport/camera path then
    // treats a local and transferred traveler identically instead of creating an away-view presentation system.
    private readonly WorldContinuum m_continuum;
    // BOOT-CONSUMED: the reserved derived-face screen count (WorldPlacementPolicyDefaults.DerivedFaceScreens) — the binder's
    // frozen derived-face slot range, re-pointed live at each delivery.
    private readonly int m_derivedFaceScreens;
    // The room's content sources, and the host that composes them. The host owns the capacity probe, the
    // dynamic-transform buffer and its slot assignment, and the rebuild-on-revision-change predicate.
    private readonly WorldSceneEmitter m_emitter;
    private readonly WorldFieldEmitter m_fields;
    private readonly FrameRateMonitor m_frameRate;
    // The marker channel's store and this frame's per-seat projected chips, plus the reusable scratch the
    // candidate list is composed into once per Dress call (not once per seat — every seat's cull reads the SAME
    // list). See ComposeMarkerCandidates/ComposeMarkerSeat.
    private readonly MarkerStore m_markers;
    private readonly IOverlayPredicateEvaluator? m_overlayFacts;
    private readonly WorldViewGraphHost? m_graphs;

    // The display extent this frame's cameras and placements share.
    private uint m_displayHeight;
    private uint m_displayWidth;
    private bool m_displayExtentSupplied;
    private FrameContext? m_graphContext;
    // The latest prepared frame's presentation rate, which the bodies lever's held poses are judged against.
    private PresentationRate m_presentationRate;

    private readonly Func<string, OverlayResolvedGlyph> m_resolveIcon;
    // The per-frame delegates over this presenter's methods, converted once: a method group converted at a call site
    // allocates a new delegate on every frame.
    private readonly Func<int, NormalizedRect?> m_matteOf;
    private readonly Func<WorldAnchor, SdfAnchor?> m_resolveLightAnchor;
    private readonly PlayerRoster m_roster;
    // The first-party puck.sdf.v1 document emitter (world.sdf.load) — a SECOND tenant of the same live composition
    // seam m_emitter already exercises, never a parallel composition point (see WorldSdfDocumentEmitter's remarks).
    private readonly WorldSdfDocumentEmitter m_sdfDocuments;
    // The seat's published mode state — whether views.cameraRig frames it instead of views.seatRig, read during dress.
    private readonly WorldSeatBindings m_seatBindings;
    private readonly WorldRenderSettings m_settings;
    // The routed-definition registry supplies the structure half of each seat's live look policy while the
    // presentation clock integrates its latched stick Y. A traveling seat therefore uses the destination's clamp,
    // exactly like pointer drag and world.view.camera, rather than silently retaining the boot world's structure.
    // Every local seat's live camera-orbit yaw/pitch — armed and shaped per that seat's own control feel, composed
    // into the resolved orbit rig at ResolveCamera. WorldClient also reads yaw to rotate an authored world-frame
    // movement pair before submission. Pointer drag and the look stick share its one policy nudge door.
    // Each local seat's live control feel — the preference half WorldSeatCameraResolver.ResolveSeatLook merges with
    // the boot document's own structure each frame; only the merged WorldAxes is consumed here. Per seat, so two
    // seats can differ in the same frame.
    // Each local seat's live-orbit rig cache (the seat rig must author an 'orbit' op — the ONLY live camera
    // mechanism this type carries; a program with no orbit op renders untouched, with no live composition at all):
    // rebuilt only when the authored orbit motion instance or that seat's composed yaw/pitch actually changed since
    // the last frame, so an unmoved drag on a stationary body costs no per-frame rig recompile — see
    // WorldSeatCameraResolver.ResolveChase, the single shared path every traveling seat uses.
    // Slot-indexed, PlayerRoster.MaxSlots entries — one live rig per seat, never shared.
    private readonly WorldSpeechClock m_speech;
    private readonly WorldTextCatalog m_text;
    // The per-seat viewport + camera publication (the cursor feed's unproject seam): republished every dressed
    // frame from the SAME resolved region/camera each seat view renders with.
    private readonly WorldSeatViewports m_viewports;

    private int m_builtDefinitionRevision;
    private int m_builtCodeRevision;
    private IReadOnlyDictionary<string, CompiledPlacementFrame>? m_facetFrames;
    // The window's own clock: the host frames' intervals summed, held while a capture converges and stepped by the world
    // under lockstep. Only what stands outside the world reads it (the window layout's transitions); the world's
    // animation reads m_worldSeconds.
    private float m_displaySeconds;
    private double m_presentedSeconds;
    private SdfProgram? m_lastProgram;

    // The derived face rows of the delivery ReconcileDelivery last reconciled, which the binder, the emitter and the
    // presentation field all read: one WorldPrototypeFacets.Derive call per delivery.
    private IReadOnlyList<WorldScreen> m_deliveredFaces = [];
    // The delivered definition's creation facets, derived again only when a part they read moves.
    private readonly WorldDocumentProduct<WorldPrototypeFacets.DerivedFacets> m_facets = new();
    // The definition delivery and neighbour revision the presentation field was built from.
    private int m_staticFieldDefinition = -1;

    private int m_staticFieldCode;

    private int m_staticFieldNeighbours = -1;
    private int m_staticFieldResponses = -1;
    private int m_staticFieldHoldings = -1;

    // The no-local-seats fallback's own narration edge (see Dress's tail): true once the "presenting the world
    // camera" line has fired for the CURRENT empty stretch, cleared the instant a seat's view fills m_views again,
    // so a later departure re-narrates instead of staying silent forever.
    private bool m_noLocalSeatsNarrated;

    private readonly OverlayMarkerChip[][] m_markerChips = new OverlayMarkerChip[PlayerRoster.MaxSlots][];
    private readonly OverlayMarkerSeat[] m_markerSeats = new OverlayMarkerSeat[PlayerRoster.MaxSlots];
    private readonly List<MarkerCandidate> m_markerCandidates = [];
    // Cached marker templates and slots per definition/state revision so steady frames skip icon/alpha/color
    // resolution and static speaker posing, re-posing only moving anchored speakers.
    private readonly List<MarkerRowCache> m_markerRowCache = [];
    private readonly List<MarkerSlotCache> m_markerSlotCache = [];
    private readonly List<int> m_dynamicMarkerSlots = [];
    private int m_markerDefinitionRevision = int.MinValue;
    private int m_markerStateRevision = int.MinValue;
    private int m_markerStateInstalls = int.MinValue;
    private int m_markerStateLifetime = int.MinValue;
    private int m_markerColorRevision = int.MinValue;

    private PresentedTick m_markerStatePresented;

    private long m_markerPoseClientRevision = long.MinValue;
    private long m_markerPoseAnimatorRevision = long.MinValue;

    private bool m_markersHaveStateBound;
    private bool m_markersHaveKeyed;

    // This frame's bounded volumes: the static placements' baked ones, then the stamp pool's slot-riding ones, then the
    // rigid assets', every one a candidate the residency's volume table selects from (SdfWorldTables.HeldVolumesOf) —
    // reused across frames and rebuilt only when one of its three source revisions moves.
    private readonly List<SdfVolume> m_volumes = new(capacity: SdfProgramBuilder.MaxVolumes);
    private readonly List<object?> m_volumeOwners = new(capacity: SdfProgramBuilder.MaxVolumes);
    private long m_volumesStaticRevision = long.MinValue;
    private long m_volumesPoolRevision = long.MinValue;
    private long m_volumesRigidRevision = long.MinValue;

    // The client's document version as the dressed frames' diagnostic source carries it, boxed.
    private Puck.World.Protocol.WorldDocumentVersion m_diagnosticVersion;
    private object? m_diagnosticSource;

    // Appends volumes to the frame's, indexed so the interface's enumerator is never boxed.
    private void AppendVolumes(IReadOnlyList<SdfVolume> volumes, IReadOnlyList<object?> owners) {
        for (var index = 0; (index < volumes.Count); index++) {
            m_volumes.Add(item: volumes[index]);
            m_volumeOwners.Add(item: ((index < owners.Count) ? owners[index] : null));
        }
    }

    private readonly WorldValueDomainGuard m_domains;
    private readonly WorldEnvironmentResolve m_environment;

    // The analytic occluders the world's creations cast, appended to the authored ones each frame.
    private readonly WorldCreationOccluders m_creationOccluders = new();
    // The shelter about the audio listener the world's shadow solution reads back, which the audio director's feeds follow.
    private readonly SdfListenerShelter m_listenerShelter = new();
    private readonly WorldShadeFields m_shadeFields = new();
    // Per-frame scratch for the listener policy: each joined seat's resolved view-camera pose, slot-indexed.
    private readonly WorldSeatCameraPose[] m_seatCameraPoses = new WorldSeatCameraPose[PlayerRoster.MaxSlots];
    private readonly Vector3[] m_lastSeatAnchorPosition = new Vector3[PlayerRoster.MaxSlots];
    private readonly Quaternion[] m_lastSeatAnchorOrientation = new Quaternion[PlayerRoster.MaxSlots];
    private readonly bool[] m_hasSeatAnchor = new bool[PlayerRoster.MaxSlots];
    private readonly bool[] m_missingSeatAnchorNarrated = new bool[PlayerRoster.MaxSlots];
    // Each seat's framing of the screen it is captured on: the camera's ease onto the screen's picture, and back.
    private readonly WorldScreenFraming[] m_screenFraming = NewScreenFraming();
    private readonly WorldTabletopFraming[] m_tabletopFraming = NewTabletopFraming();
    // The seat.join cue's edge detector: a slot's roster presence last frame.
    private readonly bool[] m_seatWasJoined = new bool[PlayerRoster.MaxSlots];
    // views.cameraRig's compiled-rig cache, one slot per seat. Slot-indexed rather than owned by WorldSeatViewState
    // because camera-mode framing is resolved here, not per-seat state.
    private readonly WorldCameraRigCompiler.Cache?[] m_cameraModeRigCache = new WorldCameraRigCompiler.Cache?[PlayerRoster.MaxSlots];
    // Each seat's reads of its routed authority's state mirror that are not rig operands: the perceived body's live
    // scale the chase framing follows.
    private readonly WorldStateLease[] m_seatReads = NewSeatReads();
    // The drawn volumes of the creation and stamp scale a chase eye last framed (WorldChaseBody.DrawnVolumes).
    private Vector4[] m_subjectDrawn = [];

    private WorldPrototype? m_subjectDrawnCreation;
    private float m_subjectDrawnScale;

    private readonly Dictionary<string, WorldCameraRigCompiler.Cache> m_heldCameraRigs = new(comparer: StringComparer.Ordinal);

    // Each seat's camera-subject resolver (NewAnchorResolvers), made on first use.
    private WorldAnchorResolver[]? m_anchorResolvers;

    private readonly List<SdfViewSnapshot> m_views = new(capacity: PlayerRoster.MaxSlots);
    // The extent the root reads each of m_views at, retained until the transition chain settles (WorldViewOutputRegions).
    private readonly List<NormalizedRect> m_viewEnvelopes = new(capacity: PlayerRoster.MaxSlots);
    private readonly WorldViewOutputRegions m_outputRegions = new();
    // The frame's views: the presentation's own (m_views), which it places, then the camera views filming the frame.
    private readonly List<SdfViewSnapshot> m_frameViews = new(capacity: PlayerRoster.MaxSlots);
    // Where the frame's cutting views are heading (SdfFrameContent.AnticipatedViews): a view whose cut or zoom has not
    // reached its goal, at that goal, so the residency readies what the view is about to reveal before it is drawn.
    private readonly List<SdfViewSnapshot> m_anticipatedViews = new(capacity: PlayerRoster.MaxSlots);
    // The program that frames each seat's view this frame, whose look the view wears (WorldCameraLook), and the clip its
    // cut placed (WorldViewCut).
    private readonly WorldCameraProgram?[] m_seatProgram = new WorldCameraProgram?[PlayerRoster.MaxSlots];
    private readonly SdfViewClip[] m_seatClip = new SdfViewClip[PlayerRoster.MaxSlots];
    // Each named camera's cut through the walls on its centre ray, by camera name.
    private readonly Dictionary<string, WorldViewCut> m_namedCameraCuts = new(comparer: StringComparer.Ordinal);
    // The screens the composed frame's seats frame: each seat whose camera has settled on the screen it engaged, that
    // screen, the seat's view in m_views, which renders at native scale, and the matte the root shows of it
    // (WorldScreenFraming.Matte, WorldViewGraphHost.FrameScreen).
    private readonly List<(WorldScreen Screen, int View, NormalizedRect Matte)> m_engagedViews = new(capacity: PlayerRoster.MaxSlots);
    private DynamicTransform[] m_transforms = [];

    // The text screens' decals: each provider re-reads the binder's live source every produced frame, so a slot rotating
    // away from text clears its decal the same frame and a slot whose live source becomes text (a magazine selection, a
    // live source verb) lights it without a definition revision.
    private readonly WorldScreenDecals m_decals;
    // The glyphs the boot world's text paints draw, read from its state mirror each frame.
    private readonly WorldSurfaceTexts m_surfaceTexts;
    // Every engine screen slot's surface transform, which moves a carried screen's picture with its carrier.
    private readonly IReadOnlyDictionary<int, Func<SdfScreenSurfaceTransform?>> m_screenTransforms;

    // The BUILTIN viewport ladder for the player at slot-order position `index` of `count`, used only when the
    // world authors no `views.layouts` (WorldViewComposer.ResolveBuiltin's fallback). NormalizedRect convention:
    // origin top-left, Y increasing down. 1 = fullscreen; 2 = side-by-side halves; 3 = big-top (full-width, top
    // half) over two bottom quarters; 4 = the 2×2 quad (index 0=TL, 1=TR, 2=BL, 3=BR). A presentation-side consumer
    // that needs a seat's ACTUAL rendered rect — authored layout included — reads WorldSeatViewports.Seat(slot)
    // instead; this ladder is not that rect once a layout is authored.
    internal static NormalizedRect LayoutRegion(int count, int index) {
        return count switch {
            1 => new NormalizedRect(
            Height: 1f,
            Width: 1f,
            X: 0f,
            Y: 0f
        ),
            2 => new NormalizedRect(
            Height: 1f,
            Width: 0.5f,
            X: (0.5f * index),
            Y: 0f
        ),
            3 => (index switch {
                0 => new NormalizedRect(
            Height: 0.5f,
            Width: 1f,
            X: 0f,
            Y: 0f
        ),
                1 => new NormalizedRect(
            Height: 0.5f,
            Width: 0.5f,
            X: 0f,
            Y: 0.5f
        ),
                _ => new NormalizedRect(
            Height: 0.5f,
            Width: 0.5f,
            X: 0.5f,
            Y: 0.5f
        ),
            }),
            _ => new NormalizedRect(
            Height: 0.5f,
            Width: 0.5f,
            X: (0.5f * (index % 2)),
            Y: (0.5f * (index / 2))
        ),
        };
    }

    // Maintains this frame's candidate marker instances ONCE (not once per seat): icons, static styles, Point markers
    // and fixed/bed speakers are resolved once per definition delivery; state-bound/keyed alphas and ring colors
    // refresh only when the mirror revision they read moves; only dynamic anchored speakers re-pose when body/stamp
    // poses move. A speaker's pose is the SAME one the audio director hears (m_audio.TryResolveSpeakerPose), so a
    // marker chip never disagrees with what the mix plays from.
    private void ComposeMarkerCandidates(WorldDefinition definition) {
        var mirror = m_client.StateMirror;
        var definitionRevision = m_client.PresentationRevision;

        if (definitionRevision != m_markerDefinitionRevision) {
            RebuildMarkerCache(definition: definition, mirror: mirror);
            m_markerDefinitionRevision = definitionRevision;
            m_markerStateRevision = mirror.Revision;
            m_markerStateInstalls = mirror.Installs;
            m_markerStateLifetime = mirror.Lifetime;
            m_markerColorRevision = mirror.ColorRevision;
            m_markerStatePresented = mirror.Presented;
            m_markerPoseClientRevision = m_client.RenderPoseRevision;
            m_markerPoseAnimatorRevision = m_animator.PoseRevision;

            return;
        }

        if (m_markerSlotCache.Count == 0) {
            return;
        }

        var stateChanged = (
            (m_markersHaveStateBound && (
                (mirror.Revision != m_markerStateRevision) ||
                (mirror.Installs != m_markerStateInstalls) ||
                (mirror.Lifetime != m_markerStateLifetime) ||
                (mirror.ColorRevision != m_markerColorRevision) ||
                (mirror.HasMovingSlots && (mirror.Presented != m_markerStatePresented))
            )) ||
            (m_markersHaveKeyed && (
                (mirror.Revision != m_markerStateRevision) ||
                (mirror.Installs != m_markerStateInstalls) ||
                (mirror.Lifetime != m_markerStateLifetime) ||
                (mirror.Presented != m_markerStatePresented)
            ))
        );

        var posesChanged = (
            (m_dynamicMarkerSlots.Count > 0) &&
            ((m_client.RenderPoseRevision != m_markerPoseClientRevision) || (m_animator.PoseRevision != m_markerPoseAnimatorRevision))
        );

        if (!stateChanged && !posesChanged) {
            return;
        }

        var compactNeeded = false;

        if (stateChanged) {
            var markers = definition.Markers;

            for (var rowIndex = 0; (rowIndex < m_markerRowCache.Count); rowIndex++) {
                var row = m_markerRowCache[rowIndex];

                if (!row.HasDynamicStyle) {
                    continue;
                }

                var marker = markers[rowIndex];

                var (chipAlpha, ringAlpha) = WorldMarkerAlphas.Resolve(
                    domains: m_domains,
                    index: rowIndex,
                    marker: marker,
                    mirror: mirror
                );
                var ringColor = (row.WantsRing
                    ? ResolveMarkerColor(
                        color: marker.Style.RingColor,
                        mirror: mirror
                    )
                    : default
                );

                row.ChipAlpha = chipAlpha;
                row.RingAlpha = ringAlpha;
                row.RingColor = ringColor;
                m_markerRowCache[rowIndex] = row;

                for (var slotIndex = row.FirstSlot; (slotIndex < row.EndSlot); slotIndex++) {
                    var slot = m_markerSlotCache[slotIndex];

                    if (slot.CandidateIndex >= 0) {
                        var candidate = m_markerCandidates[slot.CandidateIndex];

                        m_markerCandidates[slot.CandidateIndex] = candidate with {
                            ChipAlpha = chipAlpha,
                            RingAlpha = ringAlpha,
                            RingColor = ringColor,
                        };
                    }
                }
            }

            m_markerStateRevision = mirror.Revision;
            m_markerStateInstalls = mirror.Installs;
            m_markerStateLifetime = mirror.Lifetime;
            m_markerColorRevision = mirror.ColorRevision;
            m_markerStatePresented = mirror.Presented;
        }

        if (posesChanged) {
            for (var index = 0; (index < m_dynamicMarkerSlots.Count); index++) {
                var slotIndex = m_dynamicMarkerSlots[index];
                var slot = m_markerSlotCache[slotIndex];
                var resolved = m_audio.TryResolveSpeakerPose(
                    position: out var position,
                    speaker: slot.Speaker!,
                    transforms: m_transforms
                );

                if (resolved != slot.Resolved) {
                    slot.Resolved = resolved;
                    slot.Position = position;
                    m_markerSlotCache[slotIndex] = slot;
                    compactNeeded = true;
                } else if (resolved && (position != slot.Position)) {
                    slot.Position = position;
                    m_markerSlotCache[slotIndex] = slot;
                    if (slot.CandidateIndex >= 0) {
                        m_markerCandidates[slot.CandidateIndex] = (m_markerCandidates[slot.CandidateIndex] with { Position = position });
                    }
                }
            }

            m_markerPoseClientRevision = m_client.RenderPoseRevision;
            m_markerPoseAnimatorRevision = m_animator.PoseRevision;
        }

        if (compactNeeded) {
            CompactMarkerCandidates();
        }
    }
    private void RebuildMarkerCache(WorldDefinition definition, WorldStateMirror mirror) {
        m_markerRowCache.Clear();
        m_markerSlotCache.Clear();
        m_dynamicMarkerSlots.Clear();
        m_markerCandidates.Clear();
        m_markersHaveStateBound = false;
        m_markersHaveKeyed = false;

        var markers = definition.Markers;
        var speakers = definition.Speakers;

        for (var index = 0; (index < markers.Count); index++) {
            var marker = markers[index];
            var icon = m_resolveIcon(marker.Icon);

            var (chipAlpha, ringAlpha) = WorldMarkerAlphas.Resolve(
                domains: m_domains,
                index: index,
                marker: marker,
                mirror: mirror
            );
            var wantsRing = (marker.Ring is not null);
            var ringColor = (wantsRing
                ? ResolveMarkerColor(
                    color: marker.Style.RingColor,
                    mirror: mirror
                )
                : default
            );
            var hasStateBound = (
                (marker.Style.ChipAlpha.State is not null) ||
                (wantsRing && (marker.Style.RingAlpha is { State: not null })) ||
                (wantsRing && (marker.Style.RingColor is { State: not null }))
            );
            var hasKeyed = (
                (marker.Style.ChipAlpha.Keys is not null) ||
                (wantsRing && (marker.Style.RingAlpha is { Keys: not null })) ||
                (wantsRing && (marker.Style.RingColor is { Keys: not null }))
            );

            m_markersHaveStateBound |= hasStateBound;
            m_markersHaveKeyed |= hasKeyed;

            var firstSlot = m_markerSlotCache.Count;

            if (marker.Source is WorldMarkerSource.Speakers) {
                for (var speakerIndex = 0; (speakerIndex < speakers.Count); speakerIndex++) {
                    var speaker = speakers[speakerIndex];
                    var isDynamic = (speaker is WorldSpeaker.Anchored);
                    var resolved = m_audio.TryResolveSpeakerPose(
                        position: out var position,
                        speaker: speaker,
                        transforms: m_transforms
                    );
                    var ringRadius = ((wantsRing && (speaker is WorldSpeaker.Bed bed))
                        ? bed.Radius
                        : 0f
                    );
                    var slotIndex = m_markerSlotCache.Count;

                    if (isDynamic) {
                        m_dynamicMarkerSlots.Add(item: slotIndex);
                    }

                    var candidateIndex = -1;

                    if (resolved) {
                        candidateIndex = m_markerCandidates.Count;
                        m_markerCandidates.Add(item: new MarkerCandidate(
                            ChipAlpha: chipAlpha,
                            IconGlyph0: icon.Glyph0,
                            IconGlyph1: icon.Glyph1,
                            Position: position,
                            RingAlpha: ringAlpha,
                            RingColor: ringColor,
                            RingRadiusWorld: ringRadius,
                            Size: marker.Style.Size
                        ));
                    }

                    m_markerSlotCache.Add(item: new MarkerSlotCache {
                        CandidateIndex = candidateIndex,
                        Position = position,
                        Resolved = resolved,
                        RingRadiusWorld = ringRadius,
                        RowIndex = index,
                        Speaker = (isDynamic ? speaker : null),
                    });
                }
            } else if (marker.Source is WorldMarkerSource.Point point) {
                var candidateIndex = m_markerCandidates.Count;

                m_markerCandidates.Add(item: new MarkerCandidate(
                    ChipAlpha: chipAlpha,
                    IconGlyph0: icon.Glyph0,
                    IconGlyph1: icon.Glyph1,
                    Position: point.Position,
                    RingAlpha: ringAlpha,
                    RingColor: ringColor,
                    RingRadiusWorld: 0f,
                    Size: marker.Style.Size
                ));
                m_markerSlotCache.Add(item: new MarkerSlotCache {
                    CandidateIndex = candidateIndex,
                    Position = point.Position,
                    Resolved = true,
                    RingRadiusWorld = 0f,
                    RowIndex = index,
                    Speaker = null,
                });
            }

            m_markerRowCache.Add(item: new MarkerRowCache {
                ChipAlpha = chipAlpha,
                EndSlot = m_markerSlotCache.Count,
                FirstSlot = firstSlot,
                HasDynamicStyle = (hasStateBound || hasKeyed),
                IconGlyph0 = icon.Glyph0,
                IconGlyph1 = icon.Glyph1,
                RingAlpha = ringAlpha,
                RingColor = ringColor,
                Size = marker.Style.Size,
                WantsRing = wantsRing,
            });
        }
    }
    private void CompactMarkerCandidates() {
        m_markerCandidates.Clear();
        for (var slotIndex = 0; (slotIndex < m_markerSlotCache.Count); slotIndex++) {
            var slot = m_markerSlotCache[slotIndex];

            if (!slot.Resolved) {
                slot.CandidateIndex = -1;
                m_markerSlotCache[slotIndex] = slot;

                continue;
            }

            var row = m_markerRowCache[slot.RowIndex];

            slot.CandidateIndex = m_markerCandidates.Count;
            m_markerSlotCache[slotIndex] = slot;
            m_markerCandidates.Add(item: new MarkerCandidate(
                ChipAlpha: row.ChipAlpha,
                IconGlyph0: row.IconGlyph0,
                IconGlyph1: row.IconGlyph1,
                Position: slot.Position,
                RingAlpha: row.RingAlpha,
                RingColor: row.RingColor,
                RingRadiusWorld: slot.RingRadiusWorld,
                Size: row.Size
            ));
        }
    }
    // One seat's marker set: every candidate resolved to a world pose (ComposeMarkerCandidates), projected into
    // the seat's viewport, then culled to WorldMarkerCapacity.MaxChipsPerSeat nearest the camera — the same
    // bounded-admission shape the binding bar's own per-seat reservation uses. A dropped chip is off-screen
    // priority (the farthest candidates), never a nearer one.
    private OverlayMarkerSeat ComposeMarkerSeat(int slot, NormalizedRect region, in CameraSnapshot camera, uint width, uint height) {
        var budget = Math.Min(
            val1: m_markerCandidates.Count,
            val2: WorldMarkerCapacity.MaxChipsPerSeat
        );

        if (budget == 0) {
            return new OverlayMarkerSeat(
                Chips: ReadOnlyMemory<OverlayMarkerChip>.Empty,
                Viewport: region
            );
        }

        if (m_markerChips[slot].Length < budget) {
            m_markerChips[slot] = new OverlayMarkerChip[budget];
        }

        var chips = m_markerChips[slot];
        var count = 0;
        Span<float> depths = stackalloc float[WorldMarkerCapacity.MaxChipsPerSeat];

        foreach (var candidate in m_markerCandidates) {
            if (!TryProjectMarker(
                camera: in camera,
                height: height,
                pixelsPerUnit: out var pixelsPerUnit,
                px: out var px,
                py: out var py,
                region: in region,
                width: width,
                world: candidate.Position
            )) {
                continue;
            }

            var depth = Vector3.Dot(
                vector1: (candidate.Position - camera.Position),
                vector2: camera.Forward
            );
            int writeSlot;

            if (count < budget) {
                writeSlot = count++;
            } else {
                var farthest = 0;

                for (var i = 1; (i < budget); i++) {
                    if (depths[i] > depths[farthest]) {
                        farthest = i;
                    }
                }

                if (depth >= depths[farthest]) {
                    continue;
                }

                writeSlot = farthest;
            }

            depths[writeSlot] = depth;
            chips[writeSlot] = new OverlayMarkerChip(
                CenterX: px,
                CenterY: py,
                ChipAlpha: candidate.ChipAlpha,
                IconGlyph0: candidate.IconGlyph0,
                IconGlyph1: candidate.IconGlyph1,
                Pulse: false,
                PlateHalf: candidate.Size,
                RingAlpha: candidate.RingAlpha,
                RingColor: candidate.RingColor,
                RingRadiusPx: ((candidate.RingRadiusWorld > 0f)
                ? (candidate.RingRadiusWorld * pixelsPerUnit)
                : 0f),
                Selected: false
            );
        }

        return new OverlayMarkerSeat(
            Chips: chips.AsMemory(
                length: count,
                start: 0
            ),
            Viewport: region
        );
    }
    // Concatenate two row lists into one (document rows + derived rows) for the binder reconcile — a small allocation at
    // the delivery boundary only, never per-frame.
    private static IReadOnlyList<T> Concat<T>(IReadOnlyList<T> first, IReadOnlyList<T> second) {
        if (second.Count == 0) {
            return first;
        }

        var combined = new List<T>(capacity: (first.Count + second.Count));

        combined.AddRange(collection: first);
        combined.AddRange(collection: second);

        return combined;
    }
    // Rebuilds the boot world's presentation field (WorldPresentationField) from the delivered definition and faces, with
    // the neighbours' strips emitted on the frame thread, since they share the adjacency emitter's scratch with the
    // composition's own emission. The field it replaces stays published until a frame adopts the build; until then a
    // tick-locked or converging frame answers waiting (Waiting), so a still of one tick reads the field that tick delivered.
    private void RebuildStaticField(bool fixedToo) => m_presentationField.Rebuild(
        definition: m_client.Definition,
        emit: m_emitNeighbourStrips ??= builder => m_adjacencies.EmitCurrent(builder: builder, queryOnly: true),
        faces: m_deliveredFaces,
        fixedToo: fixedToo
    );

    private Action<SdfProgramBuilder>? m_emitNeighbourStrips;

    /// <summary>The <see cref="Waiting"/> reason of a tick-locked or converging frame dressed while the presentation query
    /// field its cameras and limb probes read is still building.</summary>
    public const string StaticFieldWaiting = "the presentation query field is building, and a tick-locked or converging frame shows only the field its content calls for";

    /// <inheritdoc/>
    /// <remarks>The composition's (<see cref="SdfCompositionFrameSource.Waiting"/>), then, for a tick-locked or converging
    /// frame, <see cref="StaticFieldWaiting"/> while the field the frame was dressed against still builds.</remarks>
    public string? Waiting => (m_composed.Waiting ?? ((HoldsForBuilds && m_dressedBeforeField) ? StaticFieldWaiting : null));

    // Whether the frame shows only what its content calls for, never a program or field before it.
    private bool HoldsForBuilds => (TickLocked || (m_convergence is { Completion.IsCompleted: false }));

    // Whether the latest dressed frame read the field before the one its content calls for: latched as the dress ends, so
    // a build finishing after it cannot make that frame read as complete.
    private bool m_dressedBeforeField;

    // The delivery boundary: a definition delivery (scene/screen mutation, swap, or undo) landed since the last frame,
    // so the binder's runtime source machinery reconciles to the new definition BEFORE the host rebuilds the program
    // off the live geometry — cameras FIRST, so a same-delivery View source change resolves the new camera rows.
    private void ReconcileDelivery() {
        var definitionRevision = m_client.PresentationRevision;
        var codeRevision = Puck.Abstractions.CodeRevision.Current;

        // A hot-reload edit re-derives everything a delivery derives, as a delivery of the same definition would.
        var definition = m_client.PresentationDefinition;
        var frames = definition.PlacementFrames;
        var posesMoved = !ReferenceEquals(objA: m_facetFrames, objB: frames);

        if (!posesMoved && (definitionRevision == m_builtDefinitionRevision) && (codeRevision == m_builtCodeRevision)) {
            return;
        }

        // A views-section edit recompiles each seat's chase rig from the delivered seat rig (world.row.set views.seatRig live).
        // Derive the creation facets: a creation's eyes become cameras on WorldAnchor.Placement, its faces
        // become screens at the reserved derived range. Cameras concatenate onto the document rows; the reserved
        // face range re-points the boot-registered slots. Never written to the document — recomputed each delivery.
        // A delivery that moved no part the facets read (a views row) keeps them, and with them every reader keyed on them.
        if (posesMoved || (codeRevision != m_builtCodeRevision)) { m_facets.Forget(); }
        m_facetFrames = frames;
        var facets = FacetsOf(definition);

        WorldPrototypeFacets.DerivedFacets FacetsOf(WorldDefinition definition) => m_facets.Of(document: definition, build: () => WorldPrototypeFacets.Derive(
            definition: definition,
            derivedFaceBase: WorldPlacementPolicy.DerivedFaceBase(definition: m_client.Definition),
            seating: m_client.Definition,
            derivedFaceScreens: m_derivedFaceScreens
        ));

        m_binder.ReconcileCameras(cameras: Concat(
            first: definition.Cameras,
            second: facets.Cameras
        ));
        m_binder.ReconcileScreens(materials: definition.ScreenMaterials, screens: Concat(
            first: definition.ScreenFrames,
            second: facets.Faces
        ));
        // Cable links reconcile SERVER-SIDE (Server.WorldMachineHost.ReconcileLinks, called from
        // WorldServer.Install), not here.
        // ReconcileSpeakers runs AFTER ReconcileScreens (the chiasmus: speakers consume screen slots) and before the
        // emitter's own delivery pass (whose stamp-pool reconcile runs at the rebuild the host is about to make).
        if ((definitionRevision != m_builtDefinitionRevision) || (codeRevision != m_builtCodeRevision)) {
            PrewarmNamedCameraRigs(definition: definition);
            m_audio.ReconcileSpeakers(definition: definition);
            m_text.Reconcile(definition: definition);
            m_decals.Reconcile(WorldPlacementPolicy.ScreenSpan(definition));
            m_surfaceTexts.Invalidate();
        }
        // The SAME facets.Faces the binder just reconciled its sources against, threaded to the emitter so the
        // ScreenSlab geometry it composes and the binder's bound sources never disagree about which face maps to
        // which placement — one WorldPrototypeFacets.Derive call per delivery, never two.
        m_emitter.ObserveDelivery(
            definition: definition,
            derivedFaces: facets.Faces
        );
        m_deliveredFaces = facets.Faces;
        m_builtDefinitionRevision = definitionRevision;
        m_builtCodeRevision = codeRevision;
    }

    // The presentation row of the scale register, rebuilt only when the document names another, so a frame allocates
    // none.
    private string? m_scaleRegister;
    private string? m_scaleBindingRow;

    private string? ScaleBindingRow(string? register) {
        if (!string.Equals(
            a: register,
            b: m_scaleRegister,
            comparisonType: StringComparison.Ordinal
        )) {
            m_scaleRegister = register;
            m_scaleBindingRow = ((register is null)
                ? null
                : WorldBodyStateReads.BindingRow(slot: register)
            );
        }

        return m_scaleBindingRow;
    }
    // Frames the slot's view at the region's pixel size (region × window dims), so each split keeps its own aspect.
    // The rig is the seat's chase rig by default; while its camera control application is active, views.cameraRig
    // frames it instead. The anchor is the render pose (interpolated and error-eased,
    // resolved by the client view this frame) of the seat's PERCEIVED body — the perception anchor's resolution,
    // the seat's bound body or, while possessing, the routed body — so the chase camera tracks the pose the avatar
    // is drawn at and the orbit pivot rides it live. The audio listener follows by construction: the
    // WorldSeatCameraPose this camera fills is the listener policy's per-seat candidate.
    // aimsByEye answers whether the returned camera is the seat's own first-person eye (WorldSeatView.AimsByEye).
    private CameraSnapshot ResolveCamera(int slot, NormalizedRect region, uint width, uint height, float deltaSeconds, float interpolationAlpha, out Vector3 eye, out Vector3 target, out CameraBloom bloom, out bool aimsByEye, out string source, WorldScreen? engaged = null, WorldHeldView? held = null, float share = 1f, Vector2 offset = default) {
        var route = m_continuum.Route(slot: slot);
        var views = route.Endpoint.Definition.Views;
        // A seat presented elsewhere frames in the coordinates of the world it is presented in: its camera clears, and its
        // cut walks, that world's own presentation field, and keeps out of the body it is framed through there.
        var elsewhere = m_continuum.PresentedElsewhere(slot: slot);
        var presentedHere = (elsewhere is null);
        var presentedScene = ((elsewhere is null) ? null : SceneOf(endpoint: elsewhere));
        var presentedSource = (presentedScene?.Source ?? m_client);
        using var fieldRead = presentedScene is null ? m_client.StaticField : presentedScene.QueryField();
        var presentedField = fieldRead.Field;

        if (m_continuum.TryResolvePresentedSeatPose(
            interpolationAlpha: interpolationAlpha,
            orientation: out var bodyOrientation,
            position: out var bodyPosition,
            slot: slot
        )) {
            m_lastSeatAnchorPosition[slot] = bodyPosition;
            m_lastSeatAnchorOrientation[slot] = bodyOrientation;
            m_hasSeatAnchor[slot] = true;
            m_missingSeatAnchorNarrated[slot] = false;
        } else if (m_hasSeatAnchor[slot]) {
            bodyPosition = m_lastSeatAnchorPosition[slot];
            bodyOrientation = m_lastSeatAnchorOrientation[slot];

            if (!m_missingSeatAnchorNarrated[slot]) {
                m_missingSeatAnchorNarrated[slot] = true;
                WorldClientDiagnostics.Report(channel: "world.continuum", text: $"seat {(slot + 1)} authority '{route.Endpoint.Identity}' has not delivered body:{route.EntityIndex}; holding the last continuous camera anchor");
            }
        } else {
            var fallbackBody = m_anchor.PerceivedBody(slot: slot);

            bodyPosition = m_client.Position(index: fallbackBody);
            bodyOrientation = m_client.Orientation(index: fallbackBody);
        }

        // The one live-orbit mechanism: the seat's live pointer/stick offset reaches the authored orbit op as the
        // evaluator's look INPUT (WorldSeatCameraResolver.Look composes it), never as a recompiled program — the same
        // shared path every traveling seat uses, so a destination frames identically whether the seat sits at its boot
        // or arrived through a portal. views.seatControl.yawReference selects what the composed yaw rides on top of:
        // Body adds the body's own heading (turn, and the camera swings with you); World drops it, an absolute orbit
        // independent of facing. m_client.Orientation (the sim body orientation) is never written — everything here is
        // a local presentation-only derivation.
        var definition = route.Endpoint.Definition;
        var state = RouteState(route: route);
        var view = (m_roster.Seat(slot: slot)?.View ?? throw new InvalidOperationException(message: "joined view has no seat controller"));

        // While the seat rides or drives a body whose kit authors a rider camera, that program stands in the seat rig's
        // place for every read below and for the seat's own look input.
        views = view.Ride(views: views, camera: RiderCamera(definition: definition, route: route, slot: slot));
        var modeProgram = WorldCameraPrograms.Named(views, m_seatBindings.ModeCamera(slot: slot));
        var perceivedBody = m_anchor.PerceivedBody(slot: slot);
        var seatBodyReads = m_seatReads[slot];

        // The reads follow the body the seat is framed through in the world its state comes from, whose index in a
        // world presented elsewhere is that authority's, never the boot world's perceived index.
        seatBodyReads.Bind(bodyIndex: m_continuum.FramedBody(slot: slot), mirror: state);
        var releasedGaze = view.Framings.Select(
            definition: definition,
            enabled: (presentedHere && (modeProgram is null)),
            reads: seatBodyReads
        );

        // The seat's look advances on the same fixed ticks as the body it steers, so the frame presents it at the
        // fraction the body above was interpolated at.
        var chase = view.ResolveChase(
            anchors: AnchorResolver(slot: slot),
            bodyOrientation: bodyOrientation,
            definition: definition,
            domains: m_domains,
            interpolationAlpha: interpolationAlpha,
            mirror: state,
            views: views
        );

        var anchor = new SdfAnchor(
            Orientation: bodyOrientation,
            Position: bodyPosition
        );
        var program = (modeProgram ?? views.SeatRig);

        bloom = m_settings.ResolveBloom(definition.Render, ((held is { } heldCamera) ? heldCamera.Bloom : program.Bloom), m_settings.BloomScale(seat: slot));
        var rig = ((modeProgram is not null)
            ? ResolveCameraModeRig(
                cameraRig: program,
                definition: definition,
                mirror: state,
                slot: slot
            )
            : chase
        );

        // The seat steers a camera application, and a framing row that asks for it, as it steers its chase: the live look
        // turns the program's lens.
        var applicationLook = view.ApplicationLook(
            bodyOrientation: bodyOrientation,
            interpolationAlpha: interpolationAlpha,
            views: views
        );

        if (!ReferenceEquals(objA: rig, objB: chase)) {
            rig.Look = applicationLook;
        }

        m_seatCameraRigs[slot] = rig;
        var fieldOfView = 0f;

        // The seat's rig frames the seat's perceived body, so an operand keyed $body (a chase framing's blend weight,
        // such as a body's wall or worn-screen focus) reads that body's cell; without these reads it reads its
        // fallback.
        rig.Reads = seatBodyReads;

        (eye, target, fieldOfView) = rig.Resolve(anchor: in anchor);

        if ((releasedGaze is { } gaze) && view.AdoptFramingLook(
            bodyOrientation: bodyOrientation,
            chase: chase,
            chaseDirection: (target - eye),
            direction: gaze,
            views: views
        )) {
            (eye, target, fieldOfView) = chase.Resolve(anchor: in anchor);
        }

        // The chase rig's authored orbit distance and look-at height are full-scale measurements — a shrunk body
        // needs the SAME proportional framing, not a fixed-world-unit boom aimed at a point far above its (now tiny)
        // head, so this scales BOTH offsets from the body's own root position by the seat's perceived body's live
        // scale: the look target's height above the root, then the eye's offset from that rescaled target (the orbit
        // radius the boom eases toward). Chase-rig-only, like the seatUp alignment below: a camera-mode application
        // frames its own subject's pose directly and is not an orbit around this body at all.
        var liveScale = 1f;

        if (ReferenceEquals(
            objA: rig,
            objB: chase
        )) {
            var reads = seatBodyReads;

            liveScale = WorldGaitDrivers.LiveBodyScale(
                reads: reads,
                scaleRow: ScaleBindingRow(register: definition.Population.Scale)
            );

            if (
                (liveScale > 0f) &&
                (liveScale != 1f)
            ) {
                var scaledTarget = (bodyPosition + ((target - bodyPosition) * liveScale));

                eye = (scaledTarget + ((eye - target) * liveScale));
                target = scaledTarget;
            }
        }

        // The boom rides the SEAT's up, not the world's. Authored orbit yaw/pitch place the camera about world +Y,
        // which is behind and above a body standing on world up and somewhere arbitrary for one standing anywhere
        // else — on the side of a planetoid it can sit directly over the seat's head, looking straight down the axis
        // the seat stands on. That is not only wrong to look at: it is the one configuration in which a camera-framed
        // movement direction cannot be resolved at all, because the camera's forward and the seat's up are parallel
        // and the projection onto the ground plane vanishes.
        //
        // Rotating the boom by the same alignment the movement composition uses keeps the camera behind and above in
        // the seat's OWN frame, so its forward stays square to that up and the frame the player pushes against is the
        // frame the player is looking through. A seat standing on world up aligns by identity, so every flat world's
        // camera is untouched to the bit.
        var seatUp = Vector3.Transform(
            rotation: bodyOrientation,
            value: Vector3.UnitY
        );

        if (ReferenceEquals(
            objA: rig,
            objB: chase
        )) {
            if (seatUp.LengthSquared() > 0f) {
                var alignment = view.CarriedUpAlignment(up: seatUp);

                if (alignment != Quaternion.Identity) {
                    eye = (target + Vector3.Transform(
                        rotation: alignment,
                        value: (eye - target)
                    ));
                }
            }
        }

        // The chase boom eases only while the seat frames through its own chase rig — a camera control application
        // resolves through views.cameraRig, whose framing is the possessed body's own pose and must not lag it. The
        // response is the one the program's dynamics op just reported; None passes eye/target through bit for bit.
        var viewForward = Vector3.Normalize(value: (target - eye));

        view.Follow(
            dynamics: chase.Dynamics,
            enabled: ReferenceEquals(
                objA: rig,
                objB: chase
            ),
            deltaSeconds: deltaSeconds,
            eye: ref eye,
            target: ref target
        );

        // The eye keeps out of the framed body as well as the static field, which holds no body, on the seat's own
        // spring arm, eased on the chase rig's dynamics.
        var subjectBody = (presentedHere ? perceivedBody : m_continuum.FramedBody(slot: slot));
        var subject = new WorldChaseBody(
            collider: presentedSource.Collider(index: subjectBody),
            drawn: SubjectDrawn(body: subjectBody, source: presentedSource),
            orientation: bodyOrientation,
            position: bodyPosition,
            scale: liveScale
        );
        var clearanceNear = view.Clear(
            deltaSeconds: deltaSeconds,
            dynamics: chase.Dynamics,
            enabled: ReferenceEquals(
                objA: rig,
                objB: chase
            ),
            eye: ref eye,
            field: presentedField,
            subject: subject,
            target: ref target,
            up: seatUp,
            clearance: chase.Clearance,
            control: views.SeatControl,
            scale: liveScale,
            firstPerson: chase.FirstPerson,
            feel: (m_roster.Seat(slot: slot)?.Profile?.SeatLook ?? definition.PlayerDefaults.SeatLook),
            viewForward: viewForward
        );
        var clearedEye = eye;
        var clearedTarget = target;

        // A boom through a same-world door puts the eye past the counterpart's glass, looking back through it.
        _ = WorldPortalStraddle.CarryBoom(
            anchor: bodyPosition,
            doors: WorldPortalStraddle.Doors(definition: definition),
            eye: ref eye,
            target: ref target
        );

        // A seat captured on a screen of the world it is presented in frames that screen's picture onto its matte, easing
        // in and out on the chase rig's own dynamics.
        var placed = PlacedExtent(height: height, region: region, width: width);
        var near = m_screenFraming[slot].Apply(
            deltaSeconds: deltaSeconds,
            dynamics: chase.Dynamics,
            eye: ref eye,
            fieldOfViewRadians: fieldOfView,
            held: held,
            offset: offset,
            screen: engaged,
            share: share,
            target: ref target
        );

        fieldOfView = m_screenFraming[slot].FieldOfView;
        // A seat sitting at a tabletop of the world it is presented in looks down on the board (the board view): the
        // anchor names the board in its routed world, from the context that world's authority derived
        // (WorldSeatContextSync).
        var tabletopNear = m_tabletopFraming[slot].Apply(
            aspectRatio: (placed.X / placed.Y),
            definition: definition,
            deltaSeconds: deltaSeconds,
            dynamics: chase.Dynamics,
            eye: ref eye,
            fieldOfViewRadians: fieldOfView,
            placementId: m_anchor.EngagedTabletop(slot: slot),
            seatPosition: bodyPosition,
            target: ref target
        );

        // A seat whose state holds one of its world's framing rows (views.framings) eases onto that row's camera program,
        // on the world's clock: the ease blends between bodies the world places, and a step on the display's clock
        // instead moves the camera against them by however far the two clocks part each frame.
        var framingNear = view.Framings.Apply(
            anchor: in anchor,
            anchors: AnchorResolver(slot: slot),
            carriers: m_client,
            chase: chase.Dynamics,
            definition: definition,
            deltaSeconds: m_worldFrameSeconds,
            domains: m_domains,
            eye: ref eye,
            fieldOfView: ref fieldOfView,
            // A framing the player aims looks from level, as the player's own eyes do: the chase rig's authored pitch is
            // its boom's elevation above the body, not where the seat looks.
            look: view.ApplicationLook(
                bodyOrientation: bodyOrientation,
                interpolationAlpha: interpolationAlpha,
                level: true,
                views: views
            ),
            mirror: state,
            reads: seatBodyReads,
            target: ref target
        );

        // A framing that brings the eye into the body's head hides the body in this view, as the chase rig's own
        // first-person transition does (WorldCameraViewTransition.Visibility), by the chase program's first-person eye
        // and hide radius.
        view.Framings.Hide(
            eye: eye,
            head: ((chase.FirstPerson is { } head) ? subject.Point(local: head.EyePoint) : null),
            hideRadius: ((chase.FirstPerson?.HideRadius ?? 0f) * liveScale)
        );

        // The view's cut through the walls on its centre ray: the held framing's while one holds, otherwise the seat's
        // own program's, walked along the ray the view finally looks down, through the static field of the world the seat
        // is presented in. The view's look follows the program that frames it: the framing's once the view stands nearer
        // it (WorldCameraLook).
        var framingCut = view.Framings.Cut;

        m_seatClip[slot] = view.Cut.Apply(
            cut: (framingCut ?? rig.Cut),
            deltaSeconds: deltaSeconds,
            dynamics: ((framingCut is not null) ? view.Framings.Dynamics : rig.Dynamics),
            eye: eye,
            field: presentedField,
            forward: (target - eye),
            weight: ((framingCut is not null) ? view.Framings.Weight : 1f)
        );
        m_seatProgram[slot] = (((view.Framings.Weight >= 0.5f) ? view.Framings.Program : null) ?? program);
        view.NotePresented(eye: eye, fieldOfView: fieldOfView, target: target);

        // Whether the eye and target are still the ones the clearance placed: nothing after it (a door, a screen, a
        // tabletop, a framing row) has moved them. Only then does the clearance's cutaway hold, and only then is a
        // first-person look this camera's own, so the image's centre is where the seat aims.
        var ownEye = ((eye == clearedEye) && (target == clearedTarget));

        source = ((!ownEye || (m_screenFraming[slot].Weight > 0f) || (m_tabletopFraming[slot].Weight > 0f) || (view.Framings.Weight > 0f))
            ? "framing"
            : "seat");
        aimsByEye = (presentedHere && ReferenceEquals(objA: rig, objB: chase) && view.FirstPersonLook && ownEye);

        return CameraSnapshot.LookAt(
            fieldOfViewRadians: fieldOfView,
            position: eye,
            target: target,
            viewportHeight: placed.Y,
            viewportWidth: placed.X
        ) with {
            Near = MathF.Max(
                x: MathF.Max(
                    x: MathF.Max(x: near, y: tabletopNear),
                    y: framingNear
                ),
                y: (ownEye
                    ? clearanceNear
                    : 0f
                )
            ),
        };
    }
    // The rows a screen's picture shows, from the mapping the screen last published (its source's height), or 0 before
    // its source has an extent.
    private int SourceRows(int screen) => (((m_graphs?.Screens is { } screens) && screens.TryGet(
        mapping: out var mapping,
        screen: screen
    ))
        ? mapping.Crop.Height
        : 0);
    // The matte the root shows of a view of m_views, or null when no seat frames a screen through it.
    private NormalizedRect? MatteOf(int view) {
        foreach (var engaged in m_engagedViews) {
            if (engaged.View == view) {
                return engaged.Matte;
            }
        }

        return null;
    }
    // The screen row the seat is captured on, where its picture is this frame (in its carrier's hands while a body
    // carries it), or null when it engages none or the row is gone. A carried screen whose carry authors a camera row
    // names it in held, which is the view the engagement starts on (WorldPerceptionAnchor.ScreenFramed). The row is the
    // world the seat is presented in: the boot world's, or a routed scene's, whose index the seat's routed authority
    // published (WorldSeatContextSync).
    private WorldScreen? EngagedScreenRow(int slot, out WorldCamera? held) {
        var index = m_anchor.EngagedScreen(slot: slot);

        held = null;

        if (index < 0) {
            return null;
        }

        var scene = ((m_continuum.PresentedElsewhere(slot: slot) is { } elsewhere) ? SceneOf(endpoint: elsewhere) : null);
        var definition = (scene?.Definition ?? m_client.Definition);
        var pool = (scene?.BodyStamps ?? m_animator);
        var source = (scene?.Source ?? m_client);
        // Indexed, since the rows are an interface list and a foreach over one boxes its enumerator.
        var screens = definition.ScreenFrames;

        for (var row = 0; (row < screens.Count); row++) {
            var screen = screens[row];

            if (screen.Index != index) {
                continue;
            }
            if (pool.TryCarriedScreen(
                carried: out var carried,
                client: source,
                screen: screen
            )) {
                // A held camera is resolved against the boot world's anchors (HeldView), so a routed world's carried
                // screen frames its picture alone.
                if ((scene is null) && (screen.Carry?.Camera is { } name)) {
                    var cameras = definition.Cameras;

                    for (var at = 0; (at < cameras.Count); at++) {
                        if (string.Equals(a: cameras[at].Name, b: name, comparisonType: StringComparison.Ordinal)) {
                            held = cameras[at];

                            break;
                        }
                    }
                }

                return carried;
            }

            return screen;
        }

        return null;
    }
    // Where the held camera of a carried screen stands this frame: its rig run against an anchor at the picture's face, in
    // the picture's own axes (+X right, +Y up, +Z toward the body looking at it).
    private WorldHeldView HeldView(WorldCamera camera, WorldScreen carried) {
        var right = Vector3.Normalize(value: carried.Right);
        var up = Vector3.Normalize(value: carried.Up);
        var normal = Vector3.Normalize(value: Vector3.Cross(
            vector1: right,
            vector2: up
        ));
        var rig = ResolveHeldCameraRig(
            definition: m_client.Definition,
            name: camera.Name,
            program: camera.Rig
        );
        var anchor = new SdfAnchor(
            Orientation: VectorFunctions.FromBasis(forward: normal, right: right, up: up),
            Position: carried.Origin
        );
        var (eye, target, fieldOfView) = rig.Resolve(anchor: in anchor);

        return new WorldHeldView(
            Eye: eye,
            FieldOfViewRadians: fieldOfView,
            Target: target
        ) { Bloom = camera.Rig.Bloom };
    }
    private static WorldScreenFraming[] NewScreenFraming() {
        var framing = new WorldScreenFraming[PlayerRoster.MaxSlots];

        for (var slot = 0; (slot < framing.Length); slot++) {
            framing[slot] = new WorldScreenFraming();
        }

        return framing;
    }
    private static WorldTabletopFraming[] NewTabletopFraming() {
        var framing = new WorldTabletopFraming[PlayerRoster.MaxSlots];

        for (var slot = 0; (slot < framing.Length); slot++) {
            framing[slot] = new WorldTabletopFraming();
        }

        return framing;
    }
    // The rider camera of the body the seat is framed through (WorldMount.Camera), or null when it rides and drives
    // nothing, or a body whose kit authors none. While the seat is routed to the boot authority the perception anchor
    // names the body it possesses; routed to any other, its own body is delivered with the body it rides
    // (EntitySnapshot.Mount), whichever frame it is presented in.
    private string? RiderCamera(int slot, WorldAuthorityRoute route, WorldDefinition definition) {
        int kit;

        if (m_client.Mirrors(endpoint: route.Endpoint)) {
            if (m_anchor.Possessed(slot: slot) is not (var possessed and >= 0)) {
                return null;
            }

            kit = m_client.Kit(index: possessed);
        } else if (route.Endpoint.TryMount(rider: route.Entity, mount: out var mount)) {
            kit = route.Endpoint.EntityKit(index: mount.Index);
        } else {
            return null;
        }

        return ((((uint)kit) < ((uint)definition.Kits.Count)) ? definition.Kits[kit].Mount?.Camera : null);
    }
    // The bounding spheres of the shapes the body is drawn with (WorldChaseBody.DrawnVolumes), derived again only when the
    // framed creation row or its stamp scale changes; empty for a body drawn as a catalog avatar. The body is an index of
    // the world the seat is presented in, read from that world's source.
    private ReadOnlyMemory<Vector4> SubjectDrawn(int body, IWorldStampSource source) {
        if (!WorldBodyStampCensus.TryResolveCreation(
            creation: out var creation,
            definition: (ReferenceEquals(objA: source, objB: m_client) ? m_client.Definition : source.Definition),
            index: body,
            scale: out var scale,
            source: source,
            stamps: (ReferenceEquals(objA: source, objB: m_client) ? m_animator : null)
        )) {
            return ReadOnlyMemory<Vector4>.Empty;
        }

        if (
            !ReferenceEquals(
                objA: creation,
                objB: m_subjectDrawnCreation
            ) ||
            (scale != m_subjectDrawnScale)
        ) {
            m_subjectDrawn = WorldChaseBody.DrawnVolumes(
                document: creation.EngineDocument,
                scale: scale
            );
            m_subjectDrawnCreation = creation;
            m_subjectDrawnScale = scale;
        }

        return m_subjectDrawn;
    }
    // The extent, in display pixels, of a placed rect: what a camera projects for. A collapsed axis of an arriving slot
    // counts one pixel, keeping a finite projection while it draws nothing; a positive axis stays fractional.
    private static Vector2 PlacedExtent(NormalizedRect region, uint width, uint height) => new(
        x: ((region.Width == 0f) ? 1f : (region.Width * width)),
        y: ((region.Height == 0f) ? 1f : (region.Height * height))
    );
    // What this presentation's anchors resolve against this frame: the client's render poses, the stamp pool's last
    // pack and the frame's packed transforms, for a 0-based seat (seat 1 for a view no seat owns).
    private WorldAnchorScope AnchorScope(int slot = 0) => new(
        Perception: m_anchor,
        Slot: slot,
        Source: m_client,
        Speech: m_speech,
        Stamps: m_animator,
        Transforms: m_transforms
    );
    // The resolver a seat's camera programs read their subjects through, over AnchorScope for that 0-based seat; seat 0
    // also serves every view no seat owns.
    private WorldAnchorResolver AnchorResolver(int slot = 0) => (m_anchorResolvers ??= NewAnchorResolvers())[slot];
    private WorldAnchorResolver[] NewAnchorResolvers() {
        var resolvers = new WorldAnchorResolver[PlayerRoster.MaxSlots];

        for (var slot = 0; (slot < resolvers.Length); slot++) {
            var seat = slot;

            resolvers[slot] = (WorldAnchor anchor, out SdfAnchor pose) => WorldAnchorPoses.TryResolve(anchor: anchor, pose: out pose, scope: AnchorScope(slot: seat));
        }

        return resolvers;
    }
    private IWorldCameraProgramRig ResolveCameraModeRig(WorldCameraProgram cameraRig, WorldDefinition definition, WorldStateMirror mirror, int slot) =>
        (m_cameraModeRigCache[slot] ??= new WorldCameraRigCompiler.Cache()).Resolve(
            anchors: AnchorResolver(slot: slot),
            definition: definition,
            domains: m_domains,
            interactive: true,
            mirror: mirror,
            program: cameraRig
        );
    private static WorldStateLease[] NewSeatReads() {
        var reads = new WorldStateLease[PlayerRoster.MaxSlots];

        for (var slot = 0; (slot < reads.Length); slot++) {
            reads[slot] = new WorldStateLease();
        }

        return reads;
    }
    // The state mirror a seat's camera reads its rig's operands through: the rows of the authority the seat is routed
    // to, the document the rig itself comes from. Another authority's mirror presents at that authority's own
    // fraction through its delivered snapshot, or at the delivered tick when this presentation pins the fraction.
    private WorldStateMirror RouteState(WorldAuthorityRoute route) {
        var state = m_client.StateMirrorFor(endpoint: route.Endpoint);

        if (!ReferenceEquals(
            objA: state,
            objB: m_client.StateMirror
        )) {
            state.Apply(fraction: (PinsPresentation
                ? 1f
                : m_client.Presentation.Fraction(route.Endpoint.Mirror)));
        }

        return state;
    }
    private SdfAnchor? ResolveLightAnchor(WorldAnchor anchor) => (WorldAnchorPoses.TryResolve(anchor: anchor, pose: out var pose, scope: AnchorScope())
        ? pose
        : null);
    // Resolves a color field that may be absent (a marker row's style.ringColor, meaningful only when a ring is
    // authored) — Zero (transparent black) when absent, matching every other absence-is-meaning field.
    private static RgbaColor ResolveMarkerColor(BindableColor? color, WorldStateMirror mirror) {
        if (color is not { } bound) {
            return default;
        }

        var resolved = mirror.Color(
            color: bound,
            fallback: default
        );

        return new RgbaColor(
            A: resolved.W,
            B: resolved.Z,
            G: resolved.Y,
            R: resolved.X
        );
    }
    // Resolves a named authored camera into a CameraSnapshot framed in `region`: its anchor pose (entity/part/placement/
    // group, or null = world), motion, aim, lens, and group spread. Returns
    // false when the name resolves no camera row (a faulted layout slot renders nothing rather than a bogus view).
    private bool ResolveNamedCamera(string name, NormalizedRect region, uint width, uint height, float deltaSeconds, out CameraSnapshot camera, out Vector3 target, out CameraBloom bloom, out WorldCameraProgram? program, out SdfViewClip clip) {
        camera = default;
        target = default;
        bloom = default;
        program = null;
        clip = default;

        WorldCamera? found = null;
        var cameras = m_client.Definition.Cameras;

        for (var index = 0; (index < cameras.Count); index++) {
            var row = cameras[index];

            if (string.Equals(
                a: row.Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            )) {
                found = row;

                break;
            }
        }

        if (found is not { } cameraRow) {
            return false;
        }

        bloom = m_settings.ResolveBloom(m_client.Definition.Render, cameraRow.Rig.Bloom);

        var placed = PlacedExtent(height: height, region: region, width: width);
        var pose = m_client.NamedCameraFramer(name: name, slot: 0).Resolve(
            anchors: AnchorResolver(),
            aspect: (placed.X / placed.Y),
            camera: cameraRow,
            client: m_client,
            definition: m_client.Definition,
            domains: m_domains,
            facts: m_overlayFacts,
            mirror: m_client.StateMirror,
            slot: 0,
            worldSeconds: m_worldSeconds
        );

        if (!m_namedCameraCuts.TryGetValue(key: name, value: out var cut)) {
            m_namedCameraCuts[name] = cut = new WorldViewCut();
        }

        target = pose.Target;
        program = cameraRow.Rig;
        using var fieldRead = m_client.StaticField;
        clip = cut.Apply(cut: pose.Cut, deltaSeconds: deltaSeconds, dynamics: pose.Dynamics, eye: pose.Eye, field: fieldRead.Field, forward: (target - pose.Eye), weight: 1f);
        camera = pose.Project(height: placed.Y, width: placed.X);

        return true;
    }
    // Adds a cutting view's goal to the frame's anticipated views while its cut or zoom is still easing toward it: the same
    // view with its near plane at the cut's goal depth and the field of view it leads with, so the residency's demand
    // stands where the view's clip is going, a frustum that holds every surface the clip is about to uncover.
    private void Anticipate(WorldViewCut cut, in SdfViewSnapshot view) {
        if (cut.Cut is not { } asked) {
            return;
        }

        var drawn = view.Camera;
        var tan = ((asked.LeadFieldOfView > 0f) ? MathF.Tan(x: (0.5f * asked.LeadFieldOfView)) : drawn.TanHalfFieldOfView);

        if (!(tan > 0f) || !float.IsFinite(f: tan) || ((MathF.Abs(x: (tan - drawn.TanHalfFieldOfView)) <= (1e-3f * drawn.TanHalfFieldOfView)) && (MathF.Abs(x: (cut.Goal - cut.Depth)) <= 1e-2f))) {
            return;
        }

        m_anticipatedViews.Add(item: view with {
            Camera = new CameraSnapshot(AspectRatio: drawn.AspectRatio, Forward: drawn.Forward, Position: drawn.Position, Right: drawn.Right, TanHalfFieldOfView: tan, Up: drawn.Up) {
                FrustumOffset = drawn.FrustumOffset,
                Near = cut.Goal,
            },
            Source = cut,
            CutRevision = 0,
        });
    }
    // Compiles every named camera's rig with the delivery that changed what it reads, so the first frame a layout or an
    // operator cut shows one (view.override camera <name>) only retargets it. A rig that fails to compile here is left
    // to its first use, which compiles it again and reports the failure where the camera is shown.
    private void PrewarmNamedCameraRigs(WorldDefinition definition) {
        var cameras = definition.Cameras;

        for (var index = 0; (index < cameras.Count); index++) {
            var row = cameras[index];

            try {
                m_client.NamedCameraFramer(name: row.Name, slot: 0).Prepare(anchors: AnchorResolver(), camera: row, definition: definition, domains: m_domains, mirror: m_client.StateMirror);
            } catch (Exception exception) when ((exception is InvalidOperationException or ArgumentException or KeyNotFoundException)) { }
        }
    }
    private IWorldCameraProgramRig ResolveHeldCameraRig(WorldDefinition definition, string name, WorldCameraProgram program) {
        if (!m_heldCameraRigs.TryGetValue(
            key: name,
            value: out var cache
        )) {
            cache = new WorldCameraRigCompiler.Cache();
            m_heldCameraRigs[name] = cache;
        }

        return cache.Resolve(
            anchors: AnchorResolver(),
            definition: definition,
            domains: m_domains,
            mirror: m_client.StateMirror,
            program: program
        );
    }
    // Updates a pipeline instance's pointer state for this frame, in the slot's OWN pixel space (origin top-left, y
    // down): the pointer's CLIENT position maps to FRAME pixels by the same per-axis frame/client scale
    // WorldCursorFeed.Decide applies (the presenters stretch the produced frame over the whole back buffer), then into
    // the instance's pixels through the mapping its pane last published (WorldViewGraphHost.PublishPanes), the pane as the
    // display last showed it, which reports a point off the pane too, so a drag that leaves it keeps tracking. The
    // position moves only while the pointer is pressed. No pointer feed, no reported hardware position (as offscreen), or
    // a pane that published no mapping leaves the state untouched.
    private void UpdatePipelinePointer(WorldViewGraphHost.Entry entry, string name, uint width, uint height) {
        if (
            (m_graphs is not { ReadPointer: { } readPointer } graphs) ||
            !graphs.TryGetPane(
                instance: name,
                mapping: out var pane
            )
        ) {
            return;
        }

        var sample = readPointer();

        if (!sample.HasPosition) {
            return;
        }

        var framePosition = sample.ClientPosition;
        var clientWidth = m_viewports.ClientWidth;
        var clientHeight = m_viewports.ClientHeight;

        if (
            (clientWidth > 0) &&
            (clientHeight > 0)
        ) {
            framePosition = new Vector2(
                x: (sample.ClientPosition.X * (width / ((float)clientWidth))),
                y: (sample.ClientPosition.Y * (height / ((float)clientHeight)))
            );
        }

        var coordinate = pane.MapDisplayPoint(
            displayHeight: ((int)height),
            displayWidth: ((int)width),
            point: FixedVector2.FromVector2(value: framePosition)
        ).Coordinate;

        if (sample.Pressed) {
            entry.Pointer = coordinate.ToVector2();
        }

        entry.PointerWasDown = sample.Pressed;
    }
    // Perspective-projects a world point into a seat viewport's pixel space through the seat's own CameraSnapshot
    // frame. False behind the near plane or generously outside the view (the clip rect would discard the pixels
    // anyway — this just skips the record). pixelsPerUnit is the on-screen scale at the point's DEPTH (a ring's
    // world-radius -> px conversion; an approximation that reads as a radius indicator, not a perspective-correct
    // 3D circle — deliberate).
    private static bool TryProjectMarker(in CameraSnapshot camera, in NormalizedRect region, uint width, uint height, Vector3 world, out float px, out float py, out float pixelsPerUnit) {
        px = 0f;
        py = 0f;
        pixelsPerUnit = 0f;

        if (
            !camera.TryProject(
                depth: out var depth,
                ndc: out var ndc,
                world: world
            ) ||
            (depth < 0.05f) ||
            (MathF.Abs(x: ndc.X) > 1.5f) ||
            (MathF.Abs(x: ndc.Y) > 1.5f)
        ) {
            return false;
        }

        var regionHeight = (region.Height * height);

        px = ((region.X * width) + ((0.5f + (0.5f * ndc.X)) * (region.Width * width)));
        py = ((region.Y * height) + ((0.5f - (0.5f * ndc.Y)) * regionHeight));
        pixelsPerUnit = ((regionHeight * 0.5f) / (depth * camera.TanHalfFieldOfView));

        return true;
    }

    /// <summary>Gets or sets whether the world's view instance has completed an image (<c>RenderGraphRuntime.TryLatestImage</c>),
    /// which a view must have before the root shows it, so a capture is never served over a stand-in; or
    /// <see langword="null"/> before a render root is attached, when no view is shown.</summary>
    public Func<int, bool>? ViewRendered { get; set; }

    /// <summary>Prepares the render graph's frame before its runtime schedules it: reconciles a definition delivered since
    /// the last frame first, so the screens and cameras the instances' reads are declared from are the delivered ones and a
    /// screen retargeted to a view shows it on the frame of the change, then publishes the screens' content for the
    /// frame (<see cref="IWorldScreenPresenter.Publish"/>), so every source the frame acquires sees one answer from
    /// the capture gate, then reconciles the document's <c>views.graphs</c> rows and the screens' source instances onto
    /// the runtime. The world's capture then hands every graph instance this frame's presented tick and time,
    /// places its freshly composed views and panes, advances each pane's
    /// clock, and hands it the camera, pointer and time from that same composition. It then publishes the mapping of
    /// every pane the root draws (<see cref="WorldViewGraphHost.PublishPanes"/>), which the
    /// pane pointer, the picker and the hit walk read. The tick is the state mirror's delivered engine tick and the time
    /// the mirror's presented engine tick at this frame's interpolation fraction (one for an offscreen presentation), in
    /// seconds, so a pass reads no wall clock. A lone view covering the whole display with no matte is not shown at any
    /// render scale, since the view reconstructs its own output: the root then stands for the world itself and publishes
    /// it as no pane. Whether a pane covers the whole display decides whether pixels no view
    /// covers owe the letterbox color (<see cref="WorldViewGraphHost.PlaceViews"/>). The package captures the world
    /// before scheduling, so camera composition and placement both reach that frame's schedule; a frame whose residency
    /// renders a held frame places the retained composition instead (<see cref="PresentHeldFrame"/>).</summary>
    /// <param name="context">The host's frame context.</param>
    public void PrepareGraph(in FrameContext context) => PrepareGraphCore(context: FrozenContext(context: in context));

    private void PrepareGraphCore(in FrameContext context) {
        m_graphContext = context;
        // The frame context's target extent IS the launcher's live client area (window.Width/Height at this frame's
        // BeginFrame) — the one place the World side can learn it. Published for the cursor feed's client→frame
        // mapping (see WorldCursorFeed.Decide); the per-seat views carry the FIXED frame extent instead.
        m_viewports.PublishClientExtent(
            width: context.TargetWidth,
            height: context.TargetHeight
        );
        // A delivered screen or camera change reaches the binder before it publishes and before the graph host declares
        // the world instance's reads, so a screen retargeted to a view the frame already renders (a HUD root) reads it
        // this frame instead of showing dark glass until the next. The capture's own call is then a no-op.
        ReconcileDelivery();
        m_binder.Publish(context: in context);
        AdvanceDynamicResolution(context: in context);
        m_presentationRate = PresentationRate.Of(context: in context);
        m_settings.RateIntervals.Advance(frameSeconds: context.FrameDeltaSeconds, rate: m_presentationRate);
        // The stamp pools pack during the captures that follow, so they rate their bodies by this frame's step flags and
        // levers, none while the frame is held for a settled capture: the boot world's and every routed scene's, whose
        // frames take this frame's levers (WorldRoutedScene.Dress); a session rendered through a residency of its own
        // takes them as its capture starts (PresentStamps).
        m_frameRates = RatesOf(rates: m_settings.UpdateRates, settles: SettlesCapture);
        PresentStamps(pool: m_animator);
        foreach (var scene in m_routedScenes.Values) { PresentStamps(pool: scene.BodyStamps); }

        if (m_graphs is not { } graphs) {
            return;
        }

        graphs.BeginFrame(
            rate: m_presentationRate,
            views: m_client.Definition.Views
        );
    }

    // The update rates this frame's stamp pools pack by (PresentStamps), as PrepareGraph decided them.
    private SdfUpdateRates m_frameRates;

    /// <summary>Hands a stamp pool this frame's presentation rate and update rates, which its next pack rates its bodies
    /// by: none while the frame is held for a settled capture. The boot world's pool and every routed scene's take them
    /// as the graph is prepared; a session rendered through a residency of its own takes them as its capture
    /// starts.</summary>
    /// <param name="pool">The pool.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pool"/> is <see langword="null"/>.</exception>
    public void PresentStamps(WorldCreationInstances pool) {
        ArgumentNullException.ThrowIfNull(argument: pool);
        pool.PresentAt(rate: m_presentationRate, rates: m_frameRates);
    }

    /// <summary>Gets the frame the presentation dressed last, whose levers a session rendered through a residency of its
    /// own takes (<see cref="WorldSessionSceneEmitter.HostFrame"/>), or <see langword="null"/> before the first.</summary>
    public SdfFrame? DressedFrame => m_dressedFrame;
    /// <summary>Gets or sets the work that follows this frame's composed cameras and graph placements, before the
    /// runtime schedules it, such as the editor comparison's placement and viewport record.</summary>
    public Action? FrameComposed { get; set; }
    /// <summary>Gets or sets what fits the named sky layers to the final consuming views. The callback receives the
    /// resolved sky and display dimensions after every camera and its resolution policy have been dressed.</summary>
    public Action<List<SdfViewSnapshot>, SdfSky, uint, uint>? FitSkyViews { get; set; }

    // Runs after the world's one capture has dressed its cameras, including when convergence reuses a frozen frame.
    private void PlaceComposedFrame() {
        if ((m_graphContext is not { } context) || (m_graphs is not { } graphs)) {
            return;
        }
        m_graphContext = null;

        var width = m_displayWidth;
        var height = m_displayHeight;
        var presented = PresentedFrame(context: in context);

        graphs.Present(frame: in presented);
        graphs.WriteParameters(mirror: m_client.StateMirror);
        var panesCover = false;

        var slots = m_composer.Slots;

        for (var index = 0; (index < slots.Count); index++) {
            var composed = slots[index];

            panesCover |= (
                (composed.Instance is not null) &&
                (composed.Region == new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f))
            );
        }

        // A framed screen's view shows only its matte, and what no view covers is the letterbox, in the screen's fill.
        graphs.PlaceViews(
            envelopes: m_viewEnvelopes,
            letterboxColor: ((m_engagedViews.Count > 0)
                ? WorldScreenFraming.Fill(screen: m_engagedViews[0].Screen)
                : null),
            mattes: ((m_engagedViews.Count > 0)
                ? m_matteOf
                : null),
            panesCover: panesCover,
            rendered: ViewRendered,
            sharpness: m_settings.UpscaleSharpness,
            views: m_views
        );

        for (var index = 0; (index < slots.Count); index++) {
            var composed = slots[index];
            var region = composed.Region;

            if (
                (composed.Instance is not { } name) ||
                !graphs.Place(
                    envelope: m_outputRegions.Pane(
                        composer: m_composer,
                        instance: name,
                        region: region
                    ),
                    instance: name,
                    region: region,
                    sharpness: m_settings.UpscaleSharpness
                ) ||
                !graphs.TryGet(
                    entry: out var entry,
                    name: name
                )
            ) {
                continue;
            }

            var instanceDeltaSeconds = entry.AdvanceClock(presentedSeconds: presented.Time);

            UpdatePipelinePointer(
                entry: entry,
                height: height,
                name: name,
                width: width
            );
            entry.Node.Frame = (presented with {
                Pointer = entry.Pointer,
                PointerDown = entry.PointerWasDown,
                Time = entry.ClockSeconds,
                TimeDelta = instanceDeltaSeconds,
            });
        }

        foreach (var (screen, _, matte) in m_engagedViews) {
            graphs.FrameScreen(
                region: matte,
                screen: screen.Index
            );
        }

        graphs.PublishPanes(
            displayHeight: height,
            displayWidth: width
        );
        if (m_frameScreenRateCodes is { } codes) {
            graphs.WriteScreenRateCodes(codes: codes);
        }
        FrameComposed?.Invoke();
    }
    // The frame values every graph instance presents this frame, at the frame's interpolation fraction, or one for an
    // offscreen presentation. The state tick a capture of the frame names is the tick of the world the seat sees
    // (PresentedTick), which is another authority's when the seat is presented elsewhere.
    private ShaderFrameValues PresentedFrame(in FrameContext context) {
        var frame = WorldViewGraphHost.PresentedFrame(
            fraction: (PinsPresentation
                ? 1f
                : ((float)context.InterpolationAlpha)),
            mirror: m_client.StateMirror,
            previousSeconds: m_presentedSeconds
        ) with { StateTick = PresentedTick };

        m_presentedSeconds = frame.Time;

        return frame;
    }

    /// <summary>Sets the display extent the next frame's graph is prepared against, as the host resizes its display:
    /// <see cref="PrepareGraph"/> places panes and publishes pane mappings over it before the world
    /// producer captures that frame. Own cameras and viewports use this extent even when a camera export asks the shared
    /// residency for a larger frame. Without a supplied display extent, <see cref="CaptureFrame"/> uses its requested extent.</summary>
    /// <param name="width">The display's width, in pixels.</param>
    /// <param name="height">The display's height, in pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is
    /// zero.</exception>
    public void ResizeDisplay(uint width, uint height) {
        ArgumentOutOfRangeException.ThrowIfZero(value: width);
        ArgumentOutOfRangeException.ThrowIfZero(value: height);

        m_displayWidth = width;
        m_displayHeight = height;
        m_displayExtentSupplied = true;
    }

    /// <summary>Gets a value indicating whether every frame presents bound state at the delivered tick itself rather
    /// than interpolated toward it — set for an offscreen presentation, whose captures pin the fraction to one.</summary>
    public bool PinsStateFraction { get; init; }
    /// <summary>Gets the trace each framed seat's camera eye, presented body and interpolation fraction are recorded in,
    /// or <see langword="null"/> to record none (<c>world.view.motion</c>).</summary>
    public WorldSeatMotionTrace? MotionTrace { get; init; }
    /// <summary>Gets the optional controller whose nullable observer records finite public frame-input traces.</summary>
    public WorldPresentationProbe? PresentationProbe { get; init; }
    /// <summary>Gets the explicit lighting-convergence intent, independent of tick-locked clocks and exposure.</summary>
    public Func<bool>? LightingConvergence { get; set; }
    /// <summary>Gets or sets whether the render chain owes a settled capture, the one that holds presentation. Such a
    /// frame presents the completed simulation tick itself, including body poses, rather than interpolating from its
    /// predecessor; a presented capture reads frames as the display shows them and does not pin them.</summary>
    public Func<bool>? CapturePending { get; set; }
    /// <summary>Gets or sets whether presentation runs in lockstep with the ticks (<c>world.lockstep</c>): every frame
    /// presents the completed tick itself, as a frame held for a settled capture does, and advances presentation
    /// animation by the ticks completed since the last frame captured rather than by the host frame's interval.
    /// <see langword="null"/> is never.</summary>
    public Func<bool>? HistoryFree { get; set; }
    // A lockstep frame presents the completed tick itself, as an offscreen one does: interpolating from the tick before
    // would show that tick again on a frame that steps nothing, and the presentation animation would read the step back
    // and forth there on some runs and not others.
    /// <summary>Whether this frame presents the completed tick without interpolation.</summary>
    public bool PinsPresentation => (PinsStateFraction || SettlesCapture || TickLocked);

    // Whether this frame is held for a settled capture.
    private bool SettlesCapture => (CapturePending?.Invoke() ?? false);
    // Whether presentation runs in lockstep with the ticks.
    private bool TickLocked => (HistoryFree?.Invoke() ?? false);

    bool ISdfFrameDresser.TickLocked => TickLocked;

    /// <summary>Returns the display height of a filmed view through its readers, or no measurement during startup.</summary>
    public float? FilmedDisplayHeight(string name) =>
        ((m_displayExtentSupplied && (m_graphs?.DisplayHeightShareOf(instance: name) is { } share)) ? (float)(m_displayHeight * share) : null);

    // The dressed frame owns this array. Placement fills it after the current cameras have decided screen demand,
    // before the runtime schedules or uploads the frame.
    private byte[]? m_frameScreenRateCodes;

    private byte[] ScreenRateCodes() {
        var codes = new byte[WorldPlacementPolicy.ScreenSpan(definition: m_client.Definition)];

        m_frameScreenRateCodes = codes;

        return codes;
    }

    /// <summary>Returns the rated work a frame rates: none while the frame is held for a settled capture, since a rated
    /// update held from an earlier frame would show an earlier tick in the still, and the session's levers otherwise.</summary>
    /// <param name="rates">The session's rate levers.</param>
    /// <param name="settles">Whether the frame is held for a settled capture.</param>
    /// <returns>The frame's rate levers.</returns>
    public static SdfUpdateRates RatesOf(SdfUpdateRates rates, bool settles) => (settles
        ? SdfUpdateRates.None
        : rates);
    /// <inheritdoc/>
    public SdfFrame Dress(SdfProgram program, DynamicTransform[] transforms, SdfMovedTransforms moved, SdfMeshDrawList meshDraws, uint width, uint height, float deltaSeconds, float interpolationAlpha) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: transforms);

        m_transforms = transforms;
        m_presentationField.Adopt();

        // A rebuilt program is a NEW instance (the host hands back the previous one whenever the composed revision
        // held), so reference inequality IS the re-upload signal — and it covers the first frame, whose program has
        // never been on the GPU.
        var programChanged = !ReferenceEquals(
            objA: program,
            objB: m_lastProgram
        );

        if (programChanged) { m_lastProgram = program; }

        // The field holds the delivered definition's static placements and screens and the neighbours' strips alone, so a
        // rebuild for a body coming or going, or for a value-only state delivery that moves no shown creation, leaves it
        // as it was. A solid row's response moves it whether or not the program composed again: the scene presents a
        // response its copies keep at hand without composing (WorldRigidAssets.PresentHoldings).
        // A delivery that moved none of the parts the field's latest build read, nor the faces it composed, leaves it
        // standing: a views row moves no solid placement or screen.
        if ((m_client.DefinitionRevision != m_staticFieldDefinition) &&
            m_presentationField.Stands(definition: m_client.Definition, faces: m_deliveredFaces)) {
            m_staticFieldDefinition = m_client.DefinitionRevision;
        }
        var fixedMoved = (
            (m_client.DefinitionRevision != m_staticFieldDefinition) ||
            (m_client.SolidResponseRevision != m_staticFieldResponses) ||
            (m_adjacencies.NeighbourRevision != m_staticFieldNeighbours) ||
            (m_builtCodeRevision != m_staticFieldCode)
        );

        if (fixedMoved || (m_client.SolidHoldingRevision != m_staticFieldHoldings)) {
            m_staticFieldCode = m_builtCodeRevision;
            m_staticFieldDefinition = m_client.DefinitionRevision;
            m_staticFieldResponses = m_client.SolidResponseRevision;
            m_staticFieldHoldings = m_client.SolidHoldingRevision;
            m_staticFieldNeighbours = m_adjacencies.NeighbourRevision;
            RebuildStaticField(fixedToo: fixedMoved);
        }

        // Emit one view per joined local seat (a 1..MaxSlots count up to the ViewportCapacity floor, so players can join
        // later without freezing the count at the first frame's). Views ride slot order; the layout ladder places each
        // by its position among the joined players. The procedural catalog's dynamic transforms are separate and always
        // supplied in full; the active-only program addresses only its avatars' stable leaf ranges.
        var joinedCount = m_roster.Count;

        // The authored `markers` section's candidate instances, resolved once for every seat's own cull below.
        ComposeMarkerCandidates(definition: m_client.PresentationDefinition);

        var quality = ViewQuality();

        m_views.Clear();
        m_previewCopies.Clear();
        m_anticipatedViews.Clear();
        m_engagedViews.Clear();
        BeginRoutedViews();
        Array.Clear(array: m_seatCameraPoses);
        m_viewports.BeginFrame();

        // The roster bookkeeping pass: the seat.join cue (a roster arrival edge, layout-independent) and the ordered
        // list of joined seat slots a composed seat slot binds against by position.
        Span<int> joinedRosterSlots = stackalloc int[PlayerRoster.MaxSlots];
        var joinedRosterCount = 0;

        for (var slot = 0; (slot < PlayerRoster.MaxSlots); slot++) {
            if (m_roster.Seat(slot: slot) is null) {
                m_seatWasJoined[slot] = false;

                continue;
            }

            if (!m_seatWasJoined[slot]) {
                m_seatWasJoined[slot] = true;
                m_audio.SubmitCue(
                    eventToken: WorldAudioCue.SeatJoin,
                    site: m_client.Position(index: m_anchor.PerceivedBody(slot: slot))
                );
            }

            // A transferred seat remains the same roster participant and keeps the same composed layout slot.
            // The per-slot camera below resolves its routed body through WorldContinuum, so no presentation mode
            // changes at the authority boundary.
            joinedRosterSlots[joinedRosterCount++] = slot;
        }

        // Compose the window: layout selection + eased transition. An empty authored layout list falls through to
        // the built-in seat ladder.
        var cameraOverride = m_composition.EffectiveCamera;

        m_composer.Compose(
            joinedCount: joinedCount,
            views: m_client.Definition.Views,
            layoutOverride: m_composition.ActiveLayout,
            cameraOverride: cameraOverride,
            elapsedSeconds: m_displaySeconds
        );

        var transitionScale = m_composer.CurrentRenderScale;
        // The seat-UI fallback for a camera-only layout: the first camera-bearing slot's resolved (region, camera),
        // published below for every joined seat the layout binds no seat slot to, so the cursor, the radial wheel,
        // and pointer unprojection ride the view the player is actually looking at instead of vanishing with the
        // seat slot.
        var seatViewFallback = (Index: -1, Name: ((string?)null), Target: Vector3.Zero);
        var markerSeatCount = 0;
        Span<bool> seatSlotBound = stackalloc bool[PlayerRoster.MaxSlots];
        // Indexed, since the list is an interface and a foreach over it boxes its enumerator every frame.
        var composedSlots = m_composer.Slots;

        for (var slotIndex = 0; (slotIndex < composedSlots.Count); slotIndex++) {
            var composed = composedSlots[slotIndex];
            var region = composed.Region;

            // An instance slot is placed over the SDF world by the render graph's root (PrepareGraph), so the world
            // renders no view for it.
            if (composed.Instance is not null) {
                continue;
            }

            if (
                (composed.Camera is { } operatorName) &&
                string.Equals(
                    a: operatorName,
                    b: WorldViewComposer.OperatorCameraName,
                    comparisonType: StringComparison.Ordinal
                )
            ) {
                if (m_composition.OperatorCamera is { } pose) {
                    var placed = PlacedExtent(height: height, region: region, width: width);
                    var free = CameraSnapshot.LookAt(
                        fieldOfViewRadians: pose.FieldOfViewRadians,
                        position: pose.Eye(),
                        target: (pose.Eye() + pose.Forward()),
                        viewportHeight: placed.Y,
                        viewportWidth: placed.X
                    );

                    m_views.Add(item: new SdfViewSnapshot(
                        Camera: free,
                        Region: region
                    ) {
                        // The operator's shot is the view's source: a delta move continues it and keeps the temporal
                        // history and exposure, while a pose, look or orbit is a new shot and cuts them like a teleport.
                        CutRevision = ViewCut(index: m_views.Count, source: m_composition.OperatorShot!, revision: 0),
                        Source = m_composition.OperatorShot,
                        Bloom = m_settings.ResolveBloom(m_client.Definition.Render),
                        BloomQuality = m_settings.BloomQuality,
                        Quality = quality,
                        RenderScale = m_settings.RenderCeiling,
                        ResolvedRenderScale = transitionScale,
                        UpscaleSharpness = m_settings.UpscaleSharpness,
                    });
                    if (seatViewFallback.Index < 0) {
                        seatViewFallback = ((m_views.Count - 1), operatorName, (free.Position + free.Forward));
                    }
                }

                continue;
            }
            if (composed.Camera is { } cameraName) {
                // Named cameras share the live resolution setting with seat cameras, including a layout transition's dip.
                if (ResolveNamedCamera(
                    bloom: out var namedBloom,
                    camera: out var namedCamera,
                    clip: out var namedClip,
                    deltaSeconds: deltaSeconds,
                    height: height,
                    name: cameraName,
                    program: out var namedProgram,
                    region: region,
                    target: out var namedTarget,
                    width: width
                )) {
                    var framer = m_client.NamedCameraFramer(name: cameraName, slot: 0);
                    var namedView = WorldCameraLook.Dress(program: namedProgram, view: new SdfViewSnapshot(
                        Camera: namedCamera,
                        Region: region
                    ) {
                        CutRevision = ViewCut(index: m_views.Count, source: framer, revision: framer.Revision),
                        Source = framer,
                        Bloom = namedBloom,
                        BloomQuality = m_settings.BloomQuality,
                        Clip = namedClip,
                        Quality = quality,
                        RenderScale = m_settings.RenderCeiling,
                        ResolvedRenderScale = transitionScale,
                        UpscaleSharpness = m_settings.UpscaleSharpness,
                    });

                    m_views.Add(item: namedView);
                    Anticipate(cut: m_namedCameraCuts[cameraName], view: in namedView);
                    if (seatViewFallback.Index < 0) {
                        seatViewFallback = ((m_views.Count - 1), cameraName, namedTarget);
                    }
                }

                continue;
            }

            // A seat slot: bind the seat at this slot's order among the joined seats.
            if (((uint)composed.SeatOrder) >= ((uint)joinedRosterCount)) {
                continue;
            }

            var slot = joinedRosterSlots[composed.SeatOrder];
            // A seat engaged on a screen of the world it is presented in frames the screen's picture onto the matte,
            // refitted to the display every frame. Once the ease has settled on that screen the root shows only the
            // matte's part of its view: the picture already fills it, so the picture stays where it was and only what
            // lay around it turns to the matte's fill. A screen a body carries with a held camera starts on the view that
            // shows the body holding it, and a toggle (WorldPerceptionAnchor.ToggleFrame) switches between the two.
            // A screen of a routed world frames by its row alone: the binder's mappings and the root's framed panes index
            // the boot world's screens, so its source rows are unknown and its matte publishes no pane.
            var screenHere = (m_continuum.PresentedElsewhere(slot: slot) is null);
            var carried = EngagedScreenRow(held: out var holdCamera, slot: slot);

            var engaged = (m_anchor.ScreenFramed(slot: slot)
                ? carried
                : null);
            WorldHeldView? held = (((carried is not null) && (holdCamera is not null) &&
                (m_anchor.Frame(slot: slot) == WorldScreenEngagementFrame.Held))
                ? HeldView(
                    camera: holdCamera,
                    carried: carried
                )
                : null);
            var matte = ((engaged is null)
                ? region
                : WorldScreenFraming.Matte(
                    displayHeight: height,
                    displayWidth: width,
                    screen: engaged,
                    sourceRows: (screenHere ? SourceRows(screen: engaged.Index) : 0),
                    view: region
                ));
            var share = (((engaged is not null) && (region.Height > 0f))
                ? Math.Clamp(max: 1f, min: 1e-3f, value: (matte.Height / region.Height))
                : 1f);
            var matted = (
                (engaged is not null) &&
                (m_screenFraming[slot].Framed is { } settled) &&
                (settled.Index == engaged.Index)
            );
            var camera = ResolveCamera(
                aimsByEye: out var aimsByEye,
                bloom: out var bloom,
                deltaSeconds: deltaSeconds,
                engaged: engaged,
                eye: out var eye,
                height: height,
                held: held,
                interpolationAlpha: interpolationAlpha,
                offset: ((engaged is null)
                    ? Vector2.Zero
                    : WorldScreenFraming.MatteOffset(displayHeight: height, displayWidth: width, matte: matte, view: region)),
                region: region,
                share: share,
                slot: slot,
                source: out var source,
                target: out var target,
                width: width
            );

            if (matted && screenHere) {
                m_engagedViews.Add(item: (engaged!, m_views.Count, matte));
            }

            // The world the seat is presented in this frame, resolved before its grid: a seat that has just crossed
            // queries the scene of the world it crossed into, which has drawn no view of it yet and so answers no
            // surface, never the world it left; a seat that returned home queries this world again.
            var presentedElsewhere = m_continuum.PresentedElsewhere(slot: slot);

            if (presentedElsewhere is null) {
                m_seatRoutes[slot] = default;
            } else if (!ReferenceEquals(objA: m_seatRoutes[slot].Scene?.Endpoint, objB: presentedElsewhere)) {
                m_seatRoutes[slot] = (SceneOf(endpoint: presentedElsewhere), -1);
            }

            // The cursor feed's unproject seam: the SAME region + camera this view renders with, so a cursor ray
            // aims exactly where the pixel under it was drawn from. Published before the seat's grid resolves, since
            // a following grid casts the seat's pointer through this camera.
            m_viewports.Publish(
                aimsByEye: aimsByEye,
                camera: in camera,
                height: height,
                region: region,
                renderInstance: ViewProducerName(view: m_views.Count),
                routedAuthority: m_seatRoutes[slot].Scene?.Authority,
                slot: slot,
                source: source,
                target: target,
                width: width
            );
            // The live render-scale tier is each view's ceiling (RenderScale), which sizes its scratch and chooses its
            // passes: native renders its output grid directly, a lower tier reconstructs a reduced grid inside the view's
            // own package. A layout transition dips only the grid inside that ceiling (ResolvedRenderScale), which
            // allocates and rebuilds nothing, so a view at a native ceiling, which reconstructs nothing, does not dip.
            var fade = m_roster.Seat(slot: slot)!.View.Fade;
            var fadeBody = fade.Body >= 0 ? fade.Body : presentedElsewhere is null
                ? m_anchor.PerceivedBody(slot) : m_continuum.FramedBody(slot);
            var editing = SeatEdits(slot: slot);
            var seatView = WorldCameraLook.Dress(program: m_seatProgram[slot], view: new SdfViewSnapshot(
                Camera: camera,
                Region: region
            ) {
                Clip = m_seatClip[slot],
                StampFade = presentedElsewhere is null ? m_animator.FadeForBody(fadeBody, fade.Opacity) : default,
                // The seat's own guess layer, drawn in this view alone: every other view, camera, anchor and pointer ray
                // reads the shared pose (WorldCreationInstances.Guess.cs). A seat presented elsewhere takes its routed
                // scene's (WorldRoutedScene.Dress).
                PoseOverlay = (((presentedElsewhere is null) && (m_animator.GuessSlot == slot)) ? m_animator.GuessOverlay : default),
                CutRevision = ViewCut(index: m_views.Count, source: m_seatCameraRigs[slot]!, revision: m_roster.Seat(slot: slot)!.View.CutRevision),
                Source = m_seatCameraRigs[slot],
                Elsewhere = (presentedElsewhere is not null),
                DemandLead = m_graphs?.PortalReach.MotionOf(slot) ?? default,
                Grid = editing.Grid,
                // The seat's preview of what it would place, drawn in this view alone: a view of another world's scene
                // draws none, since the copy stands in this one.
                Preview = ((presentedElsewhere is null) ? editing.Preview : default),
                Bloom = bloom,
                BloomQuality = m_settings.BloomQuality,
                Quality = quality,
                // A matted view renders at native scale whatever the dynamic resolution's floor, so the picture is never
                // resampled.
                RenderScale = (matted ? 1f : m_settings.RenderCeiling),
                ResolvedRenderScale = (matted ? 1f : transitionScale),
                // The ease's weight is the view's screen fidelity: at one the framed picture's pixels reach the window
                // untouched, and as it falls the CRT treatment and the world's atmosphere and tone fade back in.
                ScreenFidelity = m_screenFraming[slot].Weight,
                UpscaleSharpness = m_settings.UpscaleSharpness,
            });

            if (presentedElsewhere is not null) {
                seatView = DressResolution(seatView, ViewProducerName(view: m_views.Count),
                    ((uint)Math.Max(val1: 1, val2: (width * region.Width))), ((uint)Math.Max(val1: 1, val2: (height * region.Height))));
                seatView = seatView with { ResolvedRenderScale = (seatView.ResolvedRenderScale * transitionScale) };
            }
            m_views.Add(item: seatView);
            if (presentedElsewhere is null) {
                Anticipate(cut: m_roster.Seat(slot: slot)!.View.Cut, view: in seatView);
            }
            // A seat presented elsewhere keeps its place among the views, so every view keeps its index, and its view
            // is latched into the scene of the world it is presented in, which renders it instead.
            if (m_continuum.PresentedElsewhere(slot: slot) is { } elsewhere) {
                RouteView(
                    endpoint: elsewhere,
                    fadeBody: fadeBody,
                    opacity: fade.Opacity,
                    seat: slot,
                    view: (m_views.Count - 1)
                );
                m_seatRoutes[slot] = m_viewRoutes[(m_views.Count - 1)];
            } else {
                m_seatRoutes[slot] = default;
            }
            // The listener-policy candidate: the SAME resolved rig the seat renders through (editor rig included),
            // so "focus" listens where the active view looks.
            m_seatCameraPoses[slot] = new WorldSeatCameraPose(
                Eye: eye,
                Forward: (target - eye),
                Joined: true
            );
            if (MotionTrace is { } trace) {
                var presentedBody = (m_continuum.TryResolvePresentedSeatPose(interpolationAlpha: interpolationAlpha, orientation: out _, position: out var bodyPosition, slot: slot)
                    ? bodyPosition
                    : Vector3.Zero);

                trace.Record(
                    alpha: ((presentedElsewhere is null) ? interpolationAlpha : m_client.Presentation.Fraction(presentedElsewhere.Mirror)),
                    body: presentedBody,
                    eye: eye,
                    slot: slot,
                    world: (presentedElsewhere?.Identity ?? "boot")
                );
            }
            seatSlotBound[slot] = true;
            m_markerSeats[markerSeatCount++] = ComposeMarkerSeat(
                camera: in camera,
                height: height,
                region: region,
                slot: slot,
                width: width
            );
        }

        for (var slot = 0; (slot < m_seatRoutes.Length); slot++) {
            if (!seatSlotBound[slot]) { m_seatRoutes[slot] = default; }
        }

        RetireRoutedScenes();

        // Published EVERY frame: an empty frame clears the chips the moment the section authors none.
        m_markers.Publish(frame: new OverlayMarkerFrame(Seats: m_markerSeats.AsMemory(
            length: markerSeatCount,
            start: 0
        )));

        if (seatViewFallback.Index >= 0) {
            var fallback = m_views[seatViewFallback.Index];
            var source = ((seatViewFallback.Name == cameraOverride) ? "override" : "framing");

            for (var order = 0; (order < joinedRosterCount); order++) {
                var slot = joinedRosterSlots[order];

                if (!seatSlotBound[slot]) {
                    m_viewports.Publish(
                        camera: fallback.Camera,
                        cameraName: seatViewFallback.Name,
                        height: height,
                        region: fallback.Region,
                        renderInstance: ViewProducerName(view: seatViewFallback.Index),
                        slot: slot,
                        source: source,
                        target: seatViewFallback.Target,
                        width: width
                    );
                }
            }
        }

        // SAFETY NET — no local seat (and no authored seatCount:0 catch-all layout) resolved a view: PrepareFrame
        // refuses 0 viewports outright ("composites 1 to N viewports"), so an empty m_views here would fail-fast
        // the whole process on the very next present rather than degrade gracefully — the last local occupant
        // departing via a portal/world.transfer is exactly this shape once the roster drops the departed seat
        // (see WorldFramePresenter's Dress remarks above). Present ONE fixed spectator view of the world instead,
        // deterministically derived from the world's OWN authored seat-spawn positions — no wall clock, no RNG;
        // float is fine, this is presentation only, nothing here feeds the sim. Narrated once on stderr when it
        // engages, and cleared the instant a rejoined seat fills m_views again so the ordinary composer path
        // resumes with no trace of the fallback ever having run.
        if (m_views.Count == 0) {
            if (!m_noLocalSeatsNarrated) {
                m_noLocalSeatsNarrated = true;

                WorldClientDiagnostics.Report(channel: "frame", text: "no local seats — presenting the world camera");
            }

            var whole = new NormalizedRect(
                Height: 1f,
                Width: 1f,
                X: 0f,
                Y: 0f
            );
            CameraSnapshot defaultSnapshot = default;
            Puck.Hosting.CameraBloom defaultBloom = default;
            SdfViewClip defaultClip = default;
            WorldCameraProgram? defaultProgram = null;
            var hasDefault = (
                (m_client.Definition.Views.DefaultCamera is { } defaultCamera) &&
                ResolveNamedCamera(
                    bloom: out defaultBloom,
                    camera: out defaultSnapshot,
                    clip: out defaultClip,
                    deltaSeconds: deltaSeconds,
                    height: height,
                    name: defaultCamera,
                    program: out defaultProgram,
                    region: whole,
                    target: out _,
                    width: width
                )
            );
            var fallbackView = new SdfViewSnapshot(
                Camera: (hasDefault
                    ? defaultSnapshot
                    : WorldOverviewCamera.Resolve(
                        height: height,
                        width: width
                    )),
                Region: whole
            ) {
                Clip = (hasDefault ? defaultClip : default),
                CutRevision = ViewCut(index: m_views.Count, source: this, revision: 0),
                Source = this,
                Bloom = (hasDefault ? defaultBloom : m_settings.ResolveBloom(m_client.Definition.Render)),
                BloomQuality = m_settings.BloomQuality,
                Quality = quality,
                RenderScale = m_settings.RenderCeiling,
                ResolvedRenderScale = 1f,
                UpscaleSharpness = m_settings.UpscaleSharpness,
            };

            m_views.Add(item: ((hasDefault && (defaultProgram is not null))
                ? WorldCameraLook.Dress(program: defaultProgram, view: fallbackView)
                : fallbackView));
        } else {
            m_noLocalSeatsNarrated = false;
        }

        for (var viewIndex = 0; (viewIndex < m_views.Count); viewIndex++) {
            var snapshot = m_views[viewIndex];
            // Routed snapshots are dressed before the scene latches them; advance each policy once per frame.
            if ((viewIndex < m_viewRoutes.Count) && (m_viewRoutes[viewIndex].Scene is not null)) { continue; }
            var dip = ((snapshot.ResolvedRenderScale > 0f) ? snapshot.ResolvedRenderScale : 1f);
            var native = (MatteOf(view: viewIndex) is not null);

            snapshot = DressResolution(snapshot, ViewProducerName(view: viewIndex),
                ((uint)Math.Max(val1: 1, val2: (width * snapshot.Region.Width))), ((uint)Math.Max(val1: 1, val2: (height * snapshot.Region.Height))),
                native: native);
            m_views[viewIndex] = (native
                ? snapshot
                : (snapshot with { ResolvedRenderScale = (snapshot.ResolvedRenderScale * dip) }));
        }
        m_outputRegions.Views(
            cameras: m_client.Definition.Cameras,
            composer: m_composer,
            envelopes: m_viewEnvelopes,
            joinedCount: joinedRosterCount
        );

        // The camera the frame's first view renders with, the spectator above included: the viewer a window fits its
        // eye to while no seat resolves a view (WorldSeatViewports.Viewer).
        m_viewports.PublishFirstView(camera: m_views[0].Camera, height: (m_views[0].Region.Height * height));

        // The camera views film this frame as views of it after its own, so they render from the world's residency.
        m_frameViews.Clear();
        m_frameViews.AddRange(collection: m_views);
        var hostViewCount = m_frameViews.Count;
        m_binder.FilmViews(
            transforms: transforms,
            views: m_frameViews,
            worldSeconds: m_worldSeconds
        );

        // Publish this frame's audio snapshot AFTER the transforms are packed and the view rigs resolved: emitter
        // poses read the packed leaf transforms; the listener reads the seat cameras once per produced
        // frame, from the produce path where render poses are already resolved. The presentation delta ages the
        // transient cue pool (visual-only clock use — audio is presentation).
        m_audio.PresentRoutedAudio(mirror: (TryRoutedView(index: out _, scene: out var audioScene, view: 0) ? audioScene.Mirror : null));
        // The renderer's latest reading of the shelter about the listener, a frame or two behind (SdfListenerShelter).
        m_audio.ListenerSheltered = m_listenerShelter.Sheltered;
        _ = m_audio.Publish(
            deltaSeconds: deltaSeconds,
            seats: m_seatCameraPoses,
            transforms: transforms
        );

        // A view clock measures the frame's first view: one environment resolves the frame, so seats sharing a split
        // screen share it.
        m_client.StateMirror.ViewPoint = ((m_frameViews.Count > 0) ? m_frameViews[0].Camera.Position : null);
        // The previews the seats' views asked for stand in the scene from its next emission.
        m_emitter.NotePreviews(previews: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_previewCopies));

        var lighting = m_environment.Resolve(
            definition: m_client.PresentationDefinition,
            revision: m_client.PresentationRevision,
            mirror: m_client.StateMirror,
            resolveLightAnchor: m_resolveLightAnchor,
            shadows: m_settings.ShadowSlots,
            layers: m_settings.SkyLayers,
            shadowSelection: m_deliveredShadows,
            skyQuality: WorldSkyLayers.TierOf(tier: m_settings.SkyQuality),
            particleBudget: m_settings.ParticleQuality?.Budget
        );

        // The creations' occluders join the authored ones, posed as the frame draws their placements and bodies.
        m_creationOccluders.AppendTo(
            eye: ((m_frameViews.Count > 0) ? m_frameViews[0].Camera.Position : Vector3.Zero),
            occluders: lighting.Occluders,
            scope: AnchorScope()
        );

        var staticVolumesRev = m_emitter.StaticVolumesRevision;
        var poolVolumesRev = m_animator.VolumesRevision;
        var rigidVolumesRev = m_animator.RigidVolumesRevision;

        if ((staticVolumesRev != m_volumesStaticRevision) || (poolVolumesRev != m_volumesPoolRevision) || (rigidVolumesRev != m_volumesRigidRevision)) {
            m_volumes.Clear();
            m_volumeOwners.Clear();
            AppendVolumes(owners: m_emitter.StaticVolumeOwners, volumes: m_emitter.StaticVolumes);
            AppendVolumes(owners: m_animator.VolumeOwners, volumes: m_animator.Volumes);
            AppendVolumes(owners: m_animator.RigidVolumeOwners, volumes: m_animator.RigidVolumes);
            m_volumesStaticRevision = staticVolumesRev;
            m_volumesPoolRevision = poolVolumesRev;
            m_volumesRigidRevision = rigidVolumesRev;
        }

        // The document version a diagnostic compares frames by, boxed once for each version rather than every frame.
        if ((m_diagnosticSource is null) || (m_diagnosticVersion != m_client.DocumentVersion)) {
            m_diagnosticVersion = m_client.DocumentVersion;
            m_diagnosticSource = m_diagnosticVersion;
        }

        m_frameScreenRateCodes = null;
        // The presentation's one frame, written again for each capture: a residency renders its own copy of it.
        m_dressedFrame = m_frameWriter.Write(
            content: new SdfFrameContent(
                Program: program,
                ProgramChanged: programChanged,
                // The world's presentation time, which a session view of this world presents its frames at too.
                Time: ((float)m_worldSeconds),
                Views: m_frameViews
            ) {
                DynamicTransforms = transforms,
                MovedTransforms = moved,
                AnticipatedViews = m_anticipatedViews,
                TickLocked = TickLocked,
                ConvergesLighting = (LightingConvergence?.Invoke() ?? false),
                // A tier view's codes: the stamp pool's bodies as its pack this frame rated them, and the screens as the
                // graph host's footprints asked for them, each copied so the frame keeps its own.
                SlotRateCodes = (m_settings.RateTints ? m_animator.SlotRateCodes.ToArray() : ReadOnlyMemory<byte>.Empty),
                ScreenRateCodes = (m_settings.RateTints ? ScreenRateCodes() : ReadOnlyMemory<byte>.Empty),
                Volumes = m_volumes,
                VolumeOwners = m_volumeOwners,
                // Every emitter's mesh draws: the static placements' and the stamp pool's, then the neighbour worlds'.
                MeshDraws = meshDraws.Draws,
                MeshDrawsRevision = meshDraws.Revision,
                MeshDrawChanges = meshDraws.Changes,
                MeshDrawChangesSerial = meshDraws.Serial,
                // The lights and the sky: render.lighting, render.sky and render.environment with every keyed value at
                // its clock's presented phase (a world.row.set render lands on the next frame).
                Lights = lighting.Lights,
                Occluders = lighting.Occluders,
                Exposure = WorldRenderSettings.Pinned(exposure: lighting.Exposure, pin: m_settings.ExposurePin),
                Sky = lighting.Sky,
                // The sky's and the media's clock: the engine tick the state mirror presented this frame's bound state
                // at, never the host frame's interval, so a frame at a given tick and fraction draws the same sky on every run.
                Clock = m_client.StateMirror.Presented,
                // render.lanes at the presented tick, resolved with the sky through the state mirror.
                WorldLanes = lighting.Lanes,
                Particles = lighting.Particles,
                // Where the audio listener stands, and the reading its shelter comes back in (listener.sheltered).
                Listener = m_audio.ListenerPosition,
                Shelter = m_listenerShelter,
                // The lattice rows the shade programs read, at the presented state.
                ShadeFields = m_shadeFields.Follow(definition: m_client.Definition, mirror: m_client.StateMirror),
                // The world lanes' names, which the shade programs' lane reads find their lanes by.
                LaneKeys = WorldShadeFields.LaneKeysOf(definition: m_client.Definition),
            },
            // Off the live definition: a world.row.set render lands on the next frame, like the lighting.
            settings: WorldRenderSettings.FrameSettingsOf(definition: m_client.Definition, environment: in lighting, indirectTier: m_settings.IndirectTier, levers: m_settings,
                shadeDefault: m_settings.ResolveShade(render: m_client.Definition.Render, scene: program)) with {
                // A frame whose render inputs match the previous one re-composites the retained image instead of
                // re-marching it; any camera, program, pose, lever or twinkle change renders.
                EnableCadenceGate = m_settings.CadenceGate,
                // A settled capture disables rated updates but keeps two-phase occlusion. Each phase preserves staged
                // order; an exact coplanar depth tie across phases can still depend on the preceding visible set.
                MeshCull = m_settings.Cull,
                MeshDetail = m_settings.Detail,
                UpdateRates = RatesOf(rates: m_settings.UpdateRates, settles: SettlesCapture),
                RateCounts = m_settings.RateCounts,
                RateIntervals = m_settings.RateIntervals,
                ViewsRate = m_settings.HeldRate(render: m_client.Definition.Render),
                DiagnosticSource = m_diagnosticSource,
                Delivery = m_stamper.Dress(),
            }
        );

        FitSkyViews?.Invoke(m_frameViews, lighting.Sky, width, height);
        m_displayDemand = m_dressedFrame.CaptureDisplayDemand(height, m_displayDemand);
        Span<Vector3> viewers = stackalloc Vector3[PlayerRoster.MaxSlots];
        var viewerCount = 0;
        foreach (var observer in m_displayDemand.Observers) {
            if (observer.Kind != SdfDisplayDemandKind.Rendered || observer.View >= hostViewCount ||
                viewerCount == viewers.Length) { break; }
            viewers[viewerCount++] = observer.Camera.Position;
        }
        m_emitter.NoteScatterViewers(viewers: viewers[..viewerCount]);
        m_animator.RateBy(counts: m_settings.RateCounts, intervals: m_settings.RateIntervals, demand: m_displayDemand,
            readings: m_settings.RateReadings, codes: m_settings.RateTints);
        // The next pack holds no body a shadow of this frame's views and lights may show.
        m_animator.ShadowBy(frame: m_dressedFrame);
        m_dressedBeforeField = m_presentationField.Pending;

        return m_dressedFrame;
    }
    /// <inheritdoc/>
    public void NotifyDeviceLost() {
        m_binder.NotifyDeviceLost();
    }

    /// <summary>Initializes a new instance of the <see cref="WorldFramePresenter"/> class, composing the world scene
    /// emitter over the snapshot-fed client view (the primer snapshot must already be delivered, so the capacity probe
    /// and the first program declare the boot seats and census active).</summary>
    /// <param name="frameRate">The frame-rate witness sampled once per captured frame (the <c>world.fps</c> verb reads it).</param>
    /// <param name="client">The snapshot-fed entity view every pose, color, and active flag is read from.</param>
    /// <param name="settings">The live render settings read every captured frame (console-mutated in real time).</param>
    /// <param name="binder">The screen binder owning the declared screens' CPU-fed GPU sources, published each frame.</param>
    /// <param name="envelope">The boot scene's envelope: the headroom the construction probe reserves, and the count a
    /// <c>puck.sdf.v1</c> document load is admitted against.</param>
    /// <param name="seatBindings">The seat's published mode state — whether <c>views.cameraRig</c> frames it instead
    /// of <c>views.seatRig</c>.</param>
    /// <param name="animator">The animated-placement replay pool.</param>
    /// <param name="audio">The narrow audio-director seam — the emitter derivation reconciled at the delivery
    /// boundary and the per-frame snapshot publisher.</param>
    /// <param name="anchor">The per-seat perception anchor — the one body index every seat-relative derivation here
    /// (camera anchor pose, seat-join cue site, crowd soft-shadow centers) resolves through.</param>
    /// <param name="composition">The shared live composition-override store (view.override layout/view.override camera) the composer reads.</param>
    /// <param name="composer">The shared window composer (layout selection + eased transitions) the world.view.state read observes.</param>
    /// <param name="viewports">The per-seat viewport + camera publication each dressed frame fills (the cursor
    /// feed's unproject seam).</param>
    /// <param name="sdfDocuments">The first-party puck.sdf.v1 document emitter (world.sdf.load composes into it) —
    /// configured here with the SAME probed floors and the reciprocal composed measurer, so a document load is
    /// checked against the live world definition exactly as a scene mutation is checked against the live document.</param>
    /// <param name="continuum">The shared authority-to-presentation-frame pose resolver.</param>
    /// <param name="text">The world-relative font catalog and packed GPU atlas.</param>
    /// <param name="adjacencies">The injected adjacency resolver shared by rendering and collision.</param>
    /// <param name="markers">The marker channel's store — published unconditionally every dressed frame (an empty
    /// authored <c>markers</c> section, or none, clears the chips).</param>
    /// <param name="resolveIcon">The boot document's icon-name resolver (badges and bound-action icons alike) — a
    /// marker row's <c>icon</c> name resolves through it, same as every other icon reference. Threaded in as a
    /// delegate (never a direct <c>WorldIconTable</c> reference) because <c>Puck.World.Client</c> cannot reference
    /// <c>Puck.World</c>, which owns the table.</param>
    /// <param name="speech">The speech clock a <see cref="WorldAnchor.RecentSpeaker"/> camera anchor reads.</param>
    /// <param name="overlayFacts">The predicate evaluator a ranked camera anchor list selects through, or
    /// <see langword="null"/> (every candidate condition then holds).</param>
    /// <param name="graphs">The host of the document's <c>views.graphs</c> rows on the render graph, or
    /// <see langword="null"/> for a presentation with no render graph, whose instance slots then show nothing.</param>
    /// <param name="editor">Each seat's editor state, or <see langword="null"/> for a fresh one with nothing moved.</param>
    /// <param name="domains">The guard that holds the last valid value of a bound value and reports its transitions.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldFramePresenter(FrameRateMonitor frameRate, WorldClient client, WorldRenderSettings settings, IWorldScreenPresenter binder, WorldSceneEnvelope envelope, WorldSeatBindings seatBindings, WorldCreationInstances animator, IWorldAudioFrameFeed audio, WorldPerceptionAnchor anchor, WorldCompositionState composition, WorldViewComposer composer, WorldSdfDocumentEmitter sdfDocuments, WorldSeatViewports viewports, WorldContinuum continuum, WorldTextCatalog text, IWorldAdjacencySource adjacencies, MarkerStore markers, Func<string, OverlayResolvedGlyph> resolveIcon, WorldSpeechClock speech, WorldValueDomainGuard domains, IOverlayPredicateEvaluator? overlayFacts = null, WorldViewGraphHost? graphs = null, WorldEditorSeats? editor = null) {
        ArgumentNullException.ThrowIfNull(argument: domains);
        ArgumentNullException.ThrowIfNull(argument: frameRate);
        Editor = (editor ?? new WorldEditorSeats());
        ArgumentNullException.ThrowIfNull(argument: client);
        ArgumentNullException.ThrowIfNull(argument: anchor);
        ArgumentNullException.ThrowIfNull(argument: speech);
        ArgumentNullException.ThrowIfNull(argument: continuum);
        ArgumentNullException.ThrowIfNull(argument: text);
        ArgumentNullException.ThrowIfNull(argument: settings);
        ArgumentNullException.ThrowIfNull(argument: binder);
        ArgumentNullException.ThrowIfNull(argument: envelope);
        ArgumentNullException.ThrowIfNull(argument: seatBindings);
        ArgumentNullException.ThrowIfNull(argument: animator);
        ArgumentNullException.ThrowIfNull(argument: audio);
        ArgumentNullException.ThrowIfNull(argument: composition);
        ArgumentNullException.ThrowIfNull(argument: composer);
        ArgumentNullException.ThrowIfNull(argument: sdfDocuments);
        ArgumentNullException.ThrowIfNull(argument: viewports);
        ArgumentNullException.ThrowIfNull(argument: adjacencies);
        ArgumentNullException.ThrowIfNull(argument: markers);
        ArgumentNullException.ThrowIfNull(argument: resolveIcon);

        m_markers = markers;
        m_resolveIcon = resolveIcon;
        m_matteOf = MatteOf;
        m_resolveLightAnchor = ResolveLightAnchor;
        m_domains = domains;
        m_environment = new WorldEnvironmentResolve(domains: domains);

        for (var slot = 0; (slot < PlayerRoster.MaxSlots); slot++) {
            m_markerChips[slot] = [];
        }

        m_viewports = viewports;
        m_composition = composition;
        m_composer = composer;
        m_continuum = continuum;
        m_text = text;

        m_audio = audio;
        // The machine-source resolver: the director diffs the binder's LIVE machines by
        // reference each produced frame, so a boot/eject/live-swap rebinds the mixer source and a machine booting
        // late into a referenced slot self-heals. Wired here — the produce path's composition point — and only ever
        // invoked from the director's pump-thread Publish.
        audio.MachineSourceResolver = binder.AudioOutput;
        binder.MachinesChanged += audio.InvalidateMachineBindings;
        m_frameRate = frameRate;
        m_client = client;
        m_presentationField = new WorldPresentationField(jobs: animator.Jobs, publish: client.PublishStaticField);
        m_decals = new WorldScreenDecals(
            catalog: () => m_text.Catalog,
            colors: new WorldBakedColors(mirror: client.StateMirror),
            screens: WorldPlacementPolicy.ScreenSpan(definition: client.Definition),
            textAt: binder.TextSourceAt
        );
        m_surfaceTexts = new WorldSurfaceTexts(catalog: () => m_text.Catalog, mirror: client.StateMirror);
        m_screenTransforms = animator.ScreenSurfaceTransforms(client: client);
        m_anchor = anchor;
        m_speech = speech;
        m_overlayFacts = overlayFacts;
        m_roster = client.Roster;
        m_settings = settings;
        m_binder = binder;
        m_seatBindings = seatBindings;
        m_animator = animator;
        m_sdfDocuments = sdfDocuments;
        m_graphs = graphs;
        if (graphs is not null) {
            settings.DisplayHeightShare = name => graphs.DisplayHeightShareOf(instance: name);
            settings.DisplayAreaShare = name => graphs.DisplayAreaShareOf(instance: name);
        }

        // Resolve the primer snapshot's render poses once so the capacity probe and the camera anchors are live before
        // the first frame. Alpha 0 is immaterial — a freshly spawned entity has previous == current pose.
        m_client.UpdateRenderPoses(alpha: 0f);

        var definition = m_client.Definition;

        m_text.Reconcile(definition: definition);

        m_derivedFaceScreens = definition.DerivedFaceScreens;
        // The emitter freezes the boot authoring policy, seeds the stamp pool, and takes the shimmer baseline; the
        // audio director's boot derivation follows (a booted world may already author speakers/facets/sounds).
        m_emitter = new WorldSceneEmitter(
            animator: animator,
            client: client,
            continuum: continuum,
            envelope: envelope,
            text: text
        );
        // One composition lays one table: the borders take their rows from the seat space the scene's pool takes its from.
        m_adjacencies = new WorldAdjacencySceneEmitter(
            client: client,
            jobs: animator.Jobs,
            source: adjacencies,
            seats: animator.Seats
        );
        m_audio.ReconcileSpeakers(definition: definition);
        m_fields = new WorldFieldEmitter(client: client);
        try {
            // ParkPosition rides SdfCompositionFrameSource's own default (below the floor, outside the camera and
            // tile-cull reach) — every emitter that hides a slot reads it back from SdfEmitContext.ParkPosition
            // rather than carrying its own copy of the value.
            m_composed = new SdfCompositionFrameSource(
                dresser: this,
                emitters: [m_emitter, m_sdfDocuments, m_adjacencies, m_fields],
                jobs: animator.Jobs,
                storage: SdfCompositionFrameSource.ProcessStorage
            );
            m_stamper = new WorldFrameStamper(read: () => (client.Span, client.Tick, client.Revision), source: m_composed);
        } catch (SdfProgramCapacityException capacity) {
            // The probe is the only place the WHOLE composed worst case exists, so it is the only place that can name
            // what did not fit. Re-raise it as this world's own refusal so the composition root reports it the way it
            // reports every other refused boot document, rather than letting an engine ceiling surface as an
            // unhandled exception out of a service factory.
            throw new WorldRenderCapacityRefusedException(
                innerException: capacity,
                message: (((((((string)$"the composed render scene exceeds the engine's {capacity.Limit}-{capacity.Capacity} ceiling — {definition.Placements.Count} placement row(s), {definition.ScreenFrames.Count} screen(s), ")
                    + $"population {definition.Population.Capacity} body slots, and ")
                    + $"{WorldAdjacencyBands.ProjectionCapacity(definition: definition)} adjacency band(s) at ")
                    + $"{WorldAdjacencyGeometry.MaximumPlacementsPerBand} solid(s) + {WorldAdjacencyGeometry.MaximumEntitiesPerBand} ")
                    + $"body(ies) each. Author fewer rows, or fewer adjacency edges (a band is reserved for every direct ")
                    + $"edge plus every derivable corner pair).")
            );
        }
        ProgramWordCapacity = m_composed.ProgramWordCapacity;
        InstanceCapacity = m_composed.InstanceCapacity;
        DynamicTransformCapacity = m_composed.DynamicTransformCapacity;

        // The scene's count adds the loaded document's materials, and a document load is admitted against the scene the
        // live definition draws: a document declares no instances, so its materials are all it can spend.
        envelope.DocumentMaterials = () => (m_sdfDocuments.CurrentProgram?.Materials.Count ?? 0);
        m_sdfDocuments.ConfigureAdmission(
            refuse: candidateProgram => WorldSceneEnvelope.Of(
                candidate: m_client.Definition,
                documentMaterials: candidateProgram.Materials.Count
            ).Cost.Exceeds()
        );

        // NEVER m_client.DefinitionRevision here: the client's primer delivery (LoopbackTransport.Bind, run
        // synchronously inside the client's OWN DI factory, before this type is ever constructed) already bumped the
        // revision once, so capturing it as the baseline would make ReconcileDelivery's very first call see "nothing
        // moved" and skip forever absent a LATER live mutation — a fresh boot with zero mutations would leave every
        // derived face (session/view/testPattern/camera/capture/qr) frozen at its reserved None placeholder forever.
        // A sentinel outside the revision's real range (which only ever counts up from 0) guarantees the first
        // ReconcileDelivery call always reconciles once, exactly like every later delivery.
        m_builtDefinitionRevision = int.MinValue;
        ObserveShadows();
        // What a response can show compiles now, as background work behind every bake on the presentation's pool, rather
        // than on the frame that first shows it. What it makes is the shared compiled-product caches, so nothing lands.
        var responses = (animator.Jobs ?? JobPool.Offline);

        responses.Submit(channel: null, job: new ResponsePreparationJob(definition: definition), owner: WorldClientJobs.OwnerOf(jobClass: JobClass.Lighting, kind: "world-responses", pool: responses));
    }

    // Prepares a definition's static responding rows (WorldPlacementStamper.ResponsePreparation), a few row-and-creation
    // pairs a unit. A refusal is reported once, and each creation left then compiles when first shown.
    private sealed class ResponsePreparationJob(WorldDefinition definition) : BackgroundJob {
        private WorldPlacementStamper.ResponsePreparation? m_preparation;

        protected override JobStep RunUnit(JobUnit unit) {
            try {
                m_preparation ??= new WorldPlacementStamper.ResponsePreparation(definition: definition);
                while (!unit.CancellationRequested && m_preparation.EmitNext()) {
                    if (unit.Spent) { return JobStep.Continue; }
                }
            } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException)) {
                WorldClientDiagnostics.Report(channel: "world.presentation", text: $"the creations responses show were not prepared ahead; each compiles when first shown: {exception.Message.ReplaceLineEndings(replacementText: " ")}");
            }
            return JobStep.Done;
        }
    }

    private struct MarkerRowCache {
        public ushort IconGlyph0;
        public ushort IconGlyph1;
        public float Size;
        public bool WantsRing;
        public bool HasDynamicStyle;
        public float ChipAlpha;
        public float RingAlpha;
        public RgbaColor RingColor;
        public int FirstSlot;
        public int EndSlot;
    }
    private struct MarkerSlotCache {
        public int RowIndex;
        public int CandidateIndex;
        public WorldSpeaker? Speaker;
        public Vector3 Position;
        public float RingRadiusWorld;
        public bool Resolved;
    }
    // One authored `markers` row instance's resolved look, cached once per Dress call (every seat's cull reads the
    // SAME candidate list — see ComposeMarkerCandidates/ComposeMarkerSeat). RingRadiusWorld is 0 for an instance
    // with no ring (no authored ring policy, or a tracked row that does not resolve the policy's field).
    private readonly record struct MarkerCandidate(
        Vector3 Position,
        float RingRadiusWorld,
        ushort IconGlyph0,
        ushort IconGlyph1,
        float ChipAlpha,
        float Size,
        RgbaColor RingColor,
        float RingAlpha
    );

    /// <summary>The frozen transform-slot count: maximum-sized catalog ranges for the detailed body band, one root
    /// slot per remaining crowd body, plus the reserved animated-placement replay pool.</summary>
    public int DynamicTransformCapacity { get; }
    /// <summary>Gets the composed dynamic-transform table's moved set, whose <c>sdf.transforms</c> counters count the
    /// rows every frame packed, compared and owed.</summary>
    public SdfMovedTransforms MovedTransforms => m_composed.MovedTransforms;
    /// <summary>Gets the composed source every frame is captured through: its frame count, the program it holds and
    /// whether a build of the next is in flight, which a wait for the baked frame reads.</summary>
    public SdfCompositionFrameSource Composed => m_composed;
    /// <inheritdoc/>
    public float FarDistance => WorldRenderFarDistance.Resolve(defaults: m_client.Definition.Render);

    /// <inheritdoc/>
    public void ObserveBuilds(Func<ISdfBuildObservation?> observe) => m_composed.ObserveBuilds(observe: observe);
    /// <inheritdoc/>
    public void AdmitBuilds(Func<SdfProgram, bool> admits) => m_composed.AdmitBuilds(admits: admits);

    /// <inheritdoc/>
    public SdfGlyphAtlas? GlyphAtlas => m_text.GlyphAtlas;
    /// <summary>The worst-case (all avatars active) instance count — the spec's <c>InstanceCapacity</c> floor.</summary>
    public int InstanceCapacity { get; }
    /// <summary>The worst-case (all avatars active) program word count — the spec's <c>ProgramWordCapacity</c> floor.</summary>
    public int ProgramWordCapacity { get; }
    /// <inheritdoc/>
    public IReadOnlyDictionary<int, Func<SdfScreenDecalFrame?>>? ScreenDecals => m_decals.Providers;
    /// <inheritdoc/>
    /// <remarks>The boot world's text paints', laid out through its own font catalog (<see cref="WorldSurfaceTexts"/>).</remarks>
    public ISdfSurfaceTexts? SurfaceTexts => m_surfaceTexts;

    /// <summary>Describes the boot world's math texts as the latest frame laid them out
    /// (<see cref="WorldSurfaceTexts.DescribeMath"/>).</summary>
    /// <returns>One line a math text slot.</returns>
    public IReadOnlyList<string> DescribeMathTexts() => m_surfaceTexts.DescribeMath();

    /// <inheritdoc/>
    /// <remarks>A carried screen's (<see cref="WorldScreen.Carry"/>) answers the frame its carrier holds it at this frame
    /// (<see cref="WorldCreationInstances.ScreenSurfaceTransforms"/>).</remarks>
    public IReadOnlyDictionary<int, Func<SdfScreenSurfaceTransform?>>? ScreenSurfaceTransforms => m_screenTransforms;
}
