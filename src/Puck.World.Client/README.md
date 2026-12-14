# Puck.World.Client

This project is the client side of the world's client/server split: everything
that turns server snapshots into rendered frames and local devices into
submitted intents. Poses arrive in per-tick `WorldSnapshot`s; intents,
commands, and session requests leave over `IServerLink`. The client never
writes an authoritative pose. Presentation may use floating point, while
the server owns deterministic state and evaluates submitted intents.
The project references `Puck.World.Protocol` for the wire
vocabulary and the link-query seam; never `Puck.World.Server`—a live
`WorldServer` reference belongs in the composition root
([`../Puck.World/README.md`](../Puck.World/README.md)), not here.

`WorldClientSeats` (implements the Server seam `IWorldEmbodiedSeats`) and
`WorldAudioDirector` stay in `Puck.World` itself rather than living here: the
audio director imports `Puck.World.Audio` types directly. `WorldFramePresenter`,
`WorldSceneEmitter`, and `WorldViewComposer` live here—their only
root-crossing dependency, the audio director, reaches them only through
`IWorldAudioFrameFeed`/`IWorldAudioCueSink` below.

`WorldSceneEnvelope` counts a world scene's render envelope on the CPU from the
definition alone: the screens' slabs, the static placements' stamp reservation
(whole creation stamps and per-shape instances), the stamp pool's and the avatar
catalog's worst cases, and the adjacency bands. Every boot reports and checks
it, and the render-capacity oracle admits each render-relevant mutation by it.
The construction probe reserves the boot scene plus
`authoringHeadroomInstances` per-shape instances, clamped to the instance
ceiling; buffers grow past that reservation, so only an engine ceiling refuses
an edit.

The animated stamp pool also separates capacity from live geometry. Its boot
probe reserves every registration and shape slot, while the running program
emits only registered shapes and groups. Empty capacity adds no placeholder
instances or mask bits. Dynamic-transform addresses stay fixed when another
registration disappears; a later edit rebuilds the compact program inside the
same reserved capacity.

An inhabited placement registers its appearance only through the body census.
Even when its creation is animated or attached, the placement must not also
register a second copy in the animated placement pool. Removing `inhabit`
restores ordinary placement ownership. The compaction laws cover that ownership
transition as well as registration removal.

Blend groups whose members inherit the same rigid animation transform use a
bound centered on their first member. Union members, authored frames, smoothing,
and outward field operations determine its radius; remote cutters do not enlarge
the solid. Independent motion, followers, chains, and domain operations retain
the conservative creation-root envelope. Primitive transform addresses stay the
same in both cases.

`WorldInspectorText` formats the shared panel/command snapshot into fixed scratch;
long output refuses the editor writer by name. `WorldPlacementCostReport` reads
the live composed program and its immutable `WorldPickMapBuilder` lookup. It
attributes exclusively owned packed words to placements and leaves shared tables
as an explicit remainder; it does not re-emit prototypes or change state.

## Seats and input

- `PlayerRoster.cs`—seat metadata: which devices sit at which of the four
  local slots, each seat's selected or pending profile, and the join/confirm
  flow (a pending seat's inputs drive the profile picker, not locomotion).
  `PlayerRoster.Devices.cs` (a sibling partial) carries the per-kind device
  vocabulary: a keyboard, mouse, or gamepad is learned through the router's own
  first-touch discovery (`InputRouter.ClassifyDeviceKind` classifies the kind
  from the signal's source family before the roster ever resolves a slot for
  it), while a camera is recorded explicitly via `ObserveDevice` and seated by
  its own default policy (the lowest occupied, camera-less slot, player 1
  first—never minting a player). Tokens are minted per kind (`keyboard<N>`,
  `mouse<N>`, `gamepad<N>`, `camera<N>`) and `TryGetSeatDevice`/`AssignDevice`
  move a camera between occupied seats; assigning one to an empty slot is
  refused because a camera never creates or counts toward player presence.
  When several devices of one
  kind share a seat, `TryGetSeatDevice` resolves whichever was assigned to it
  most recently (`world.devices` marks that one `*`).
  `DescribeDevices` takes an optional per-gamepad status lookup, so the roster holds
  no gamepad manager; `GamepadStatusText.cs` spells the battery and accessories text.
- `SeatController.cs`—the per-seat device-intent producer: typed movement
  and look samples, toggled motion input, and held channel lanes folded into
  the seat's per-tick `PlayerIntent` submission.
- `WorldPerceptionAnchor.cs`—the per-seat perception anchor: the ONE body
  index all seat-relative presentation derives from—the chase-camera anchor
  pose and seat-join cue site (`WorldFramePresenter`), the spatial-audio listener
  (through the seat's view-camera pose), the crowd soft-shadow centers
  (`WorldSceneEmitter`), and the
  `seat.<n>.position.*` HUD binding family. It resolves to the seat's bound
  body (slot n → body n) UNLESS the seat's Control route targets a body with
  capture on (possession), in which case it swaps to that body in this one
  place and every derivation follows together—a mirror route (capture off)
  or a screen route never swaps it. `WorldSeatContextSync.Publish` (in
  `Puck.World`) writes it every tick off the same grant-table read that
  publishes the `engagement` context family. `body.where` echoes it
  (`anchor=body:<n>`, 0-based) for local seats.
- `WorldGroupAnchors.cs`—resolves each group anchor's smoothed centroid and
  spread once per frame (the establishing-shot camera's live pose;
  presentation-only).

## The entity view

Rigid creation copies share one local bake and palette. Each live copy owns one root transform and one draw; articulated creations add only independently moving part slots. Storage grows from the live world, without a fixed registration or per-creation shape budget. Catalog geometry emits only for looks in use, with detail chosen by projected size. The actual render envelope, GPU draw/vertex counters, baked groups and resident bytes describe the cost. Scope depth is 4, screens are unbounded (a residency holds `SdfProgramBuilder.MaxScreenSurfaces` slots for the resident ones), bounded volumes are unbounded (a residency's volume table holds the `SdfProgramBuilder.MaxVolumes` live ones its views see nearest), and representation overflow refuses explicitly.

- `WorldClient.cs`—consumes each tick's snapshot into a double-buffered
  entity view (previous/current pose per entity) and resolves per-frame
  render poses: position lerp plus shortest-path orientation nlerp at the
  fixed-step accumulator's residual, with per-entity correction easers so an
  authority correction glides visually while the simulation pose snaps. A
  snapshot entry flagged as a teleport snaps both endpoints so nothing
  interpolates across a jump. `DeliverDefinition` (a shape change) recompiles
  the channel and target-register tables and bumps `DefinitionRevision`;
  `DeliverState` (a value-only write) stores the fresh definition for state
  reads and recompiles neither.
- `WorldFramePresenter.cs`—composes the frame the SDF renderer draws: the
  avatar catalog's animated leaves, the static scene, placements, screens, and
  viewport layout; publishes the audio director's per-frame snapshot through
  `IWorldAudioFrameFeed`.
- `WorldSceneEmitter.cs`—the boot world's own document-to-geometry emission
  path for scene rows and `puck.creation.v2` placements.
- `WorldViewComposer.cs`—offscreen view composition (the diegetic world
  cameras): layout selection and eased transitions for the main window.
- `WorldDynamicResolution.cs`, `WorldFramePresenter.DynamicResolution.cs`,
  `WorldRenderSettings.Resolution.cs`—dynamic resolution, a presentation-only
  policy that reads no simulation state. `WorldRenderSettings` keeps each view's
  live state (`WorldRenderViewResolution`: its own `WorldDynamicResolution`
  controller, an automatic-mode override and a pin) beside the view's authored
  `views.quality` row, which gives its ceiling and tier floor. Each frame
  `WorldFramePresenter.DressResolution` advances the view's controller and
  carries the result as `SdfViewSnapshot.ResolvedRenderScale`, so the grid moves
  inside the allocation the ceiling sized and no frame reallocates or resets
  history. The controller reads one load signal: the views' GPU frame time, the
  present timing where the device times nothing; without either timing source
  or a known display period it holds its grid, initially the ceiling. A pin
  overrides the load. The
  `world.render-scale` grammar (`[view] [<scale>|floor <tier>|pin <scale>|auto
  [on|off]]`) is parsed in `Puck.World`'s `WorldRenderScaleCommand` and applied
  through `WorldSessionLevers`; pins and controllers are session state and never
  enter a saved document or replay.
- `WorldOverlayCapacity.cs`—`FromSchema()`, the one bridge from
  `WorldBodiesLimits.LocalSeatCount`, `WorldHudCapacity`,
  `WorldBindingBarCapacity`, `WorldMarkerCapacity`, and the
  `BindingWheelDefinition` ring/sector bounds to the
  `Puck.Overlays.OverlayCapacity` a host constructs `OverlayPackage` with;
  the numbers cross the layering as constructor data, never restated.
- `WorldSeatCameraPose.cs`—one seat's resolved listener-policy camera pose,
  the frame source's own input to the audio director's `Publish`.
- `WorldPlacementStamper.cs`, `WorldCreationInstances.cs`, `WorldPrototypeFacets.cs`—
  the document-to-geometry emission path for scene rows and `puck.creation.v2`
  placements; `WorldSceneEmitter` drives them for the boot world. A
  body-rooted `BodyStamp` carrying a `WorldLookMotion` with `Dynamics`/
  `PartDynamics` gets a root `SecondOrderFollower3`/`4` (position/orientation)
  plus one per-part position follower per named part—the presentation-only
  float twin of `Puck.Maths.SecondOrderDynamics`, stepped once per frame in
  `PackTransforms` off a `Tick`-latched delta; `WorldSceneEmitter`'s
  catalog-avatar-root path carries the identical root follower for a
  catalog-sourced look. `WorldGaitDrivers.cs` is the per-body animation-driver
  runtime beside them: a stamped creation's declared `drivers` yield a phase and
  an eased weight each, advanced once per `PackTransforms` from the body's
  rendered pose delta and its `WorldClient.Facts`, gated by a conjunction of
  tokens that may include the client-derived `moving`/`still` (an eased rendered
  speed against `WorldGaitDrivers.MovingSpeed`, so a stride releases on a stop
  with no sim fact involved); the shapes' `swings`/`slides` compose off them—
  presentation-only, written into the dynamic transform buffer and read nowhere
  else. Both reseed on `WorldClient.PoseEpoch` moving (an
  activation, a teleport, an over-threshold correction) rather than streak a
  discontinuous pose.
  Creations with drivers also use the animated placement pool without timeline
  frames. Uninhabited placements advance from their root pose, presentation time
  and world state, with no body facts and no body-key substitution. This lets
  scenery use the same swings and parent chains as inhabitants.
  The outer owner wake guard retains unchanged placements. Driver scalar references
  participate in the manifest and lease revision, so restoring a zero cadence wakes
  its registration. `WorldGaitDrivers.Activity` keeps active clocks and remaining
  easing/follower motion scheduled independently of equal output poses, reporting
  evaluations, integrations and actual phase changes separately. `world.sdf.rig`
  lists indices or reads one placement/body rig through the shared `body.rig` builder.
- `WorldSessionSceneEmitter.cs`, `WorldAdjacencySceneEmitter.cs`—the session
  projection's and adjacency neighbour's own content emission, parallel to
  `WorldSceneEmitter`'s boot-world path. A session view keeps a `WorldCreationInstances`
  of its own, so its destination's animated, inhabited and attached creations
  draw as the boot world's do.
- `IWorldStampSource.cs`, `WorldSessionStampSource.cs`—the world a stamp pool
  roots its stamps on: the boot world's `WorldClient`, or a session's
  destination mirror read with its interpolated poses. A session's source reads
  every body of a frame from one coherent copy of the mirror's body table
  (`WorldSessionMirror.CaptureBodyImage`), taken as the scene prepares the frame
  (`WorldSessionStampSource.Present`), so a delivery landing mid-frame on the
  mirror's own thread or socket task never splits a frame across two ticks.
- `WorldBodyStampCensus.cs`, `WorldSceneMeshDraws.cs`—the creation-stamp census
  (which bodies render their creation through the pool and park their catalog
  avatar) and the static-then-pool mesh-draw composition, one each per scene.
- `WorldSdfDocumentEmitter.cs`—loads a decoded `puck.sdf.v1` document
  through `world.sdf.load` and composes it as its own `ISdfSceneEmitter`
  beside `WorldSceneEmitter`; static world-set geometry only (no dynamic
  transforms, screens, or instances), probed and composed-admission-checked
  against the same capacity envelope `WorldSceneEmitter` shares.
- `Sdf/`—the `puck.sdf.v1` document decode (`SdfDocumentDecoder.cs`,
  `SdfDocumentModel.cs`) and its declared refusals (`SdfRefusal.cs`).
- `WorldCompositionState.cs`—the delivered composition state
  `WorldViewComposer` writes and readers consume.
- `WorldSessionLeverSink.cs`—the name-keyed applier: writes an accepted
  session lever onto whichever live presentation service was registered under
  its token, the only write path for those knobs, reached only past the
  server's grant check. An unregistered token is refused by name.
- `WorldSessionLevers.cs`—the knob vocabulary (the `world.<knob>` verb names
  without their prefix) and the composition-time registration binding each to
  render settings, present pacing, the audio mix gain (`IWorldAudioLever`), or
  the binding-bar visibility. Its sibling `WorldSessionLevers.Fold.cs` folds the
  live levers back into their document sections for a `world.save` snapshot,
  creating a section only for a moved render ceiling, view quality or editor
  value; pins never fold.
- `WorldBindingBarVisibility.cs`—the live per-seat binding-bar visibility
  override the `binding-bar` lever writes and the root's bar-policy resolver
  reads.
- `WorldWindowFrustumFit.cs`—the border-pair isometry and asymmetric-frustum
  fit a cross-authority window projects through.
- `WorldAuthorityRoute.cs`, `WorldContinuum.cs`, `WorldSeatAuthorityRouter.cs`
—per-seat cross-authority routing: the selected route, the per-seat
  continuity state a route swap preserves, and the router itself. A claim may
  be published from any thread; `RouteChanged` fires only from
  `DeliverRouteChanges`, on the thread that pumps and presents, and
  `WorldSeatBindings.FollowRoutes` recomposes the changed seat there.
- `WorldSeatCameraResolver.cs`, `WorldSeatViewState.cs`, `WorldSeatViewports.cs`
—the seat-owned camera rig cache, view/pointer/cursor state, and the
  published per-seat viewport + camera a pointer consumer reads.
- `WorldTextCatalog.cs`—deterministic glyph-atlas generation for a
  world-authored font.
- `WorldCameraRigCompiler.cs`, `WorldAnchorPoses.cs`,
  `WorldScreenTextDecal.cs`—the camera-program translation, the one
  anchor-to-pose resolver every camera, light, speaker and overlay reads,
  and screen decal text.
- `Sources/`—the runtime half of an image producer: `IWorldImageProducer` and
  `IWorldImageFeed`, the `WorldImageProducers` registry a screen's `producer`
  source opens through, `WorldSourceInstances` (the render-graph source
  instances a world's screens read), the shipped `WorldTestPatternProducer` and
  `WorldQrProducer`, `WorldImageLight` (a frame's room glow), and
  `WorldCaptureGate`, which resolves every external image to its capture fill
  while a capture is armed, and an external feed with no image of its own to
  its fill always. The [World guide](../Puck.World/README.md#image-producers)
  explains how a producer registers.

## Bound state

- `WorldClient.StateMirror` is the client's `WorldStateMirror` (in
  `Puck.World.Protocol`), the one path presentation reads state through. Its
  slots are registered by the installed document's presentation manifest and by
  each seat's own reads (`WorldPresentationManifest.SeatBindings`, which
  `WorldSeatBindings` registers on the seat's routed mirror), and an install
  retires what only the previous document registered. The HUD resolver, camera
  rigs, markers, render and theme colors, the render cycle, the binding bar,
  the radial wheel and overlay predicates only look slots up
  (`WorldStateMirror.SlotOf`), which registers and reads nothing, and look them
  up again when `WorldStateMirror.Generation` moves. `WorldClient.DeliverState` refreshes the slots the delivery's
  `WorldStateStamp` moved, `DeliverSnapshot` hands the snapshot's field cells to
  the mirror's state view and refreshes the field rows they moved and the
  trait-bearing slots still moving, then publishes the complete delivery through
  `WorldStateMirror.Delivered`. The earlier state refresh publishes no partial
  delivery. `DeliverDefinition` re-resolves every slot and publishes its new
  definition and revision with the delivery, so selection detects a pure light
  reorder before its reset decision. Its next snapshot installs again after
  supplying field cells, with `completingDelivery: true`, so selection resamples even at the same
  tick without another identity reset. `WorldFramePresenter.CaptureFrame`
  applies the frame's interpolation fraction
  (pinned to one offscreen) before anything reads it. `StateMirrorFor` answers
  the mirror of the authority a seat is routed to: this one for the authority
  the client observes, and that authority's followed session mirror otherwise.
- `WorldShadowSelection.cs` consumes complete delivered samples through that
  mirror, resolving each named directional's color and weight at the delivered
  tick. It reduces them to `WorldShadowAllocator`'s bounded slots before a
  later frame can skip an intermediate delivery. It retains no borrowed
  mirror; a lock protects the candidate and slot arrays when a session's
  delivery thread and the frame reader differ. `WorldEnvironmentResolve`
  reads the selected interval, reports held slots, active handoffs and queued
  crossings, and forwards the full selection through `SdfLights.ShadowSlots`
  to the counted GPU march. Active handoffs upload each light's indices, slot
  and presented weight; shading scales each light's own shadow deficit.
  `WorldShadowAllocator` holds fixed current and prior handoff records, with
  integer crossing ticks and durations. Each read derives progress from the
  presented tick, without advancing a fade or allocating. Queued crossings
  wait for their slot, identity or fade capacity; the first delivered tick
  that clears the blocker starts the still-needed crossing. Waiting targets
  take free fade capacity before fresh crossings, oldest first and then by slot
  index. Reset installs have no fade and preserve surviving selected names in
  their held slots. Instant overflow
  releases overlapping participants and installs the new owner atomically.
  `CopyPresented` samples the selection's actual delivered interval at the frame's fraction,
  so a lazy frame mirror
  that coalesces several ticks cannot mislabel the slot report's tick. The
  report copies its slots, policy and tick under one lock. A followed session uses
  `WorldSessionMirror.ObserveDeliveredState` to reduce structural reseeds and
  every completed delivery independently of `FollowState`'s frame sampling; disposing the
  observation ends those callbacks synchronously. The fade readout and GPU
  slot policy are described in the [World guide](../Puck.World/README.md#graphics-options).
- `WorldStateLease.cs` is one holder's acquired slots: a stamp registration's
  lanes, drivers, gates, poses and effectors, a body's scale, a seat's
  state-backed binding contexts. A body's holder calls `Arrive` with what the
  body wears (its creation and look, or the document for its scale), which
  acquires the presentation manifest's templates for them before the first
  frame reads them. A `$body` key names the lease's body, and the
  lease releases its slots when the body leaves, its binding moves, or the
  mirror installs a document, so the mirror retires what nothing reads.
- `WorldBakedColors.cs` is the colors and text screen strings a build bakes (a
  creation palette's, a height field's, a text screen's ink and `{state.*}`
  placeholders), read through the mirror's color and number slots; the scene
  and field emitters and the decal cache follow a bound one's move with a
  rebuild. `WorldFieldEmitter` publishes each height field's column heights from
  the field row's slot into its `SdfHeightField`, the same slot a pass's array
  bound to `state.<field>` reads; the renderer displaces the field's baked
  reference by them as it draws, so a height change moves no program revision
  and keys no mesh.
  Text screens accept `{state.<row>[.<key>][.$target]}` for declared Int, Fixed,
  Bool and Text rows; `$body` has no screen context and is refused. `{{` and
  `}}` display literal braces, so `{{state.count}}` displays `{state.count}`.
  An absent or withheld live cell displays empty; an undeclared row or malformed
  placeholder is a load error naming the line and token. Values are formatted
  invariantly, with booleans as `true`/`false`. Each line occupies one row;
  expanded values clip at the column boundary by Unicode scalar. Explicit
  columns stay fixed; inferred columns fit the expanded width up to
  `MaxScreenDecalCells / rows`, including after later growth. Literal runs
  after unescaping must fit the grid at load. Placeholder dependencies cross
  presentation projections through the same recipient disclosure checks as
  other bound values; restricted sources refuse disclosure.
  Every named physical region uses its own origin, dimensions, cell size and
  fields. Sampled fields span all regions, while bound field rows retain their
  globally unique state-row names and their region's own row length.
- `WorldWheelRings.cs` is one seat's drawn radial: each sector's label and icon
  and the hub label, read from the wheel's label and icon rows through the
  seat's routed mirror, and rebuilt only when one of the slots it read changes
  or the mirror's registered bindings do.
- `WorldStateCells.cs` is the one keyed-cell read the rings and the binding
  bar's action icons make: a row reference parsed once, and each row and key
  looked up once among the slots the seat registered, so a read repeated every
  frame allocates nothing and still answers the live cell.
- `WorldTransformOwners.cs` is the rest state of a band of dynamic-transform
  owners, which the scene, adjacency and session emitters and the stamp pool
  use to repack only what moved (see `SdfMovedTransforms` in `Puck.SdfVm`).

## Presentation field lifetime

Read the static scene with `using var read = client.StaticField` and keep the
borrow open for every use of `read.Field`. Publication transfers ownership to
the scene. A responding-only rebuild shares the fixed evaluator across
revisions. `ReaderEpochs` lets readers finish while a replacement becomes
visible, and each part is released after the last publication using it drains.
Routed scenes follow the same rule.

A remembered field identifies a previous answer. Comparing its geometry
requires a fresh borrow. Camera clearance keeps numeric sweeps in native
storage and invalidates them if the previous geometry is unavailable. A
ground tile job borrows for the whole fork and stops when its field changes.

## Camera programs

- `WorldCameraRigCompiler.cs` translates an authored `WorldCameraProgram` into
  the document-blind IR in `Puck.SdfVm.Views` and returns an
  `IWorldCameraProgramRig`: authored subjects and `state.<row>[.<key>]` bindings
  become per-frame slots the rig refills inside `Resolve` — a bound operand from
  its `WorldStateMirror` slot (the seat's routed authority's mirror, for a seat
  rig), a subject from the live document — so no caller
  can evaluate against a stale binding by missing an ordering step. `Retarget`
  repoints a cached rig at a newly delivered document;
  `Look` carries the seat's live orbit delta (inert on a program compiled
  non-interactive); `Fit` reports an authored `fitGroup`, which
  `WorldNamedCameraFramer` applies through `SdfCameraGroupFramer` over the
  bounding spheres `WorldGroupAnchors` resolved for the camera's group anchor in
  the same frame.
  `WorldCameraRigCompiler.Cache` is the one compiled-rig cache slot every
  caching call site holds: it recompiles when the authored program instance or
  any definition collection `Compile` reads (`cameras`, `curves`, `dynamics`,
  `views`) has been replaced, and retargets otherwise.
- Free Cam is a possession, not a second integrator: a `seatModes` state
  targeting `"camera"` possesses the seat's `camera-seat-<slot>` inhabited
  placement through the ordinary Engage door, and the seat's view resolves
  through `views.cameraRig` on this same pipeline.

## The binding-authoring layer

- `WorldSeatBindings.cs`—the per-seat compiled `IInputBindings`: engine
  default ⊕ world overlays ⊕ profile bindings ⊕ live session rebinds, and the
  context-derivation state machine that picks a seat's active group. Besides
  the built-in roster/engagement/layout/editor families and a world's own AUTHORED
  `seatModes` families (`WorldSeatModeFamily`, flipped by `player.mode`), a
  `state:<row>` family reads the routed world's scalar value or the
  controlled body's keyed value, allowing gameplay-rule state writes to swap
  whole control groups. A world overlay carrying its own `when` composes only
  while that state condition holds; `SyncSeat` recomposes the seat the tick a
  gated overlay's own condition flips (a per-overlay signature compared
  against the routed definition, never a per-tick poll).
- `WorldFramePresenter.Editor.cs`—each seat's marks (`marks`): the first row
  that holds for its body, read from its routed mirror, gives its lattice,
  cursor and mark rings and ghost, and every aim the row names is solved once a
  frame along the seat's live aim (`WorldAimEvaluation.Solve` over the seat's
  presented surfaces), so the ghost stands where the authority's solve of the
  same aim lands. Without a holding row, a seat whose page binds the
  construction tool's verbs sees its held module posed by
  `WorldSocketMount.TryMount` and judged by `WorldSocketMount.Meets`.
  `WorldRigidAssets.Previews.cs` draws a ghost as one rigid copy of the
  creation's own template that no world holds (`SdfMeshInstance.Preview`), which
  only the view whose `SdfViewSnapshot.Preview` range holds its slot rasters,
  casting no shadow. `WorldEditorSeats.cs` holds each seat's construction tool
  (module, turn, brush), whether its view drew marks this frame, and the height
  its following lattice rides.
- `WorldAffordances.cs`—the process command vocabulary check every binding
  document validates against.
- `CommandVocabulary.cs`—the command-name string constants
  (`PlayerCommandNames`, with the pure function `RoutedChannelCommandName`,
  and `WorldWheelCommandNames`) the root player and wheel command modules in
  `Puck.World` forward their own declarations to, single-sourced here since
  the binding-authoring files above cannot reference those root types.
- `PlayerAssignmentCommand.cs`—the shared `player.assign` definition and
  outcome narration over `PlayerRoster`; the root module registers this exact
  definition and command-level laws drive it through `CommandRegistry`.

## Audio and documents

- `IWorldAudioLever.cs`—the narrow write (`SetMasterVolume`) onto the root
  `WorldAudioDirector` that `WorldSessionLeverSink` holds instead of the
  concrete type, the same interface boundary `IWorldScreenPresenter` uses.
- `IWorldAudioCueSink.cs`—the narrow write (`SubmitCue`) `WorldSceneEmitter`
  fires world-event cues through.
- `IWorldAudioFrameFeed.cs`—the narrow read/write `WorldFramePresenter` drives
  every produced frame (`Publish`, `ReconcileSpeakers`,
  `TryResolveSpeakerPose`, the `MachineSourceResolver` binding); extends
  `IWorldAudioCueSink` rather than re-declaring `SubmitCue`, since a frame
  source's need is that seam's need plus these four. See
  [`../Puck.World/Audio/README.md`](../Puck.World/Audio/README.md) for the
  audio director itself.

## Verifying

Client behavior is verified by running the game and looking, plus the console
read-backs that echo client state (`world.players`, `player.bindings`,
`screen.state`, `player.mode`). See
[`../Puck.World/README.md`](../Puck.World/README.md) for the run recipe and
console contract.

## Documentation

📚 [Worlds and federation](../../docs/overview.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
