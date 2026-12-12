# Frame provenance

A window may draw a session's picture from a scene another stream feeds (its
world's own replica, a shared scene's lead, a stream relayed from another
process) only while the authority says that stream's picture is the session's.
[The withdrawal chokepoint](withdrawal-chokepoint.md#7-two-viewers-share-only-on-the-authoritys-proof)
built that as a proof compared at a frame door, and review rounds kept finding
races in it (B1 to B9 below). A design that replaced the proof with coverage
records carried by the stream was reviewed in turn and rated unsound (P1 to
P11 below). This memo answers a different question first. Nothing here is
built.

## The question: is drawing one stream's scene for another session worth this boundary now?

**No. This memo recommends deferring it.** Each session is drawn only from the
mirror its own stream feeds, and there is no coverage, proof, stamp or frame
door. The owner approved it in the order [the owner's ruling](#the-owners-ruling)
gives.

Four reasons, in order of weight.

1. **The reviews do not converge, and the cause is structural.** A stream's own
   recipient may see everything its mirror holds at any moment, so a frame can
   read the mirror whenever it likes and only a cut needs ordering. A session
   drawn from another stream may see that stream's content only over part of
   its life, and the part changes inside the stream's span. Every read of the
   carrier then needs to know exactly which records it read, and so does every
   product kept from it. P1 to P8 are that one requirement met at eight
   places: the capture, the pose endpoints, emitted programs and mesh
   stand-ins, the standing, the authority's commit, the wire image, cues, and
   retained output. Answering them gives the whole presentation pipeline a
   second key beside the span, and every later retained product owes that key
   by convention.
2. **The memory bar does not rest on it.** The owner's bar is "a world is
   resident once however many views show it". The lead's ruling from it
   ([decision 10](../streaming-and-memory.md#decision-10-a-world-is-resident-once-and-an-instance-is-an-overlay-on-it))
   is that what is a function of a world's content is held once and only an
   instance's own state is held per instance. That is built by keying each
   store by content at its own door: one mesh region for every residency
   (`SdfMeshRegionStore`), one library (`SdfMeshLibrary`, handed to the World's
   residency, every routed scene and every session residency alike), one tier
   board, one trace geometry. A second residency of a world already draws the
   meshes the first one placed. Sharing by content key is sound without any
   statement from the authority, because a session shares only a product of
   content its own stream delivered. Coverage adds something else on top: one
   scene (one mirror's draw records, shadows, lighting volume and frame work)
   serving several sessions.
3. **The breach has no reader today.** *(A reading of the code and the
   chokepoint memo, not a run.)* A shared frame is drawn from a stream the
   presenting process already holds for its own display: the in-process
   authority's replica, which is the operator's and unfiltered by design
   ([the shared display](withdrawal-chokepoint.md#where-the-guarantee-stops)),
   or a remote client's own delivery (`WorldSessionRelay` shows a screen only
   from "the stream's own picture"). No message carries a screen's rendered
   picture to another process. The boundary therefore decides what a screen
   shows to someone who already has the content. It starts to protect a
   second party when a screen's picture travels (frames as a delivery, a
   relayed window), and that work is not built.
4. **The cost of deferring is bounded and measurable**, and is counted next.

### What deferring costs

Counts are from the code on this branch. The memory figures are the readings
decision 10 recorded on the RTX 2060 (Direct3D 12, a warm store, the debug
benchmark route) when the debug world's own session windows drew a second
scene; they were taken before the stores were keyed by content and have not
been taken again since.

**Where a residency is added.** Sharing removes a residency only when a
session looks at a world the presentation also draws for someone else. That is
two cases:

- a window, mirror or portal of the world a seat stands in (`SessionFeed.Home`,
  and `WorldFramePresenter.AttachWindow` when a seat is presented in a routed
  world);
- two sessions the authority found alike by scene identity though their
  disclosure classes differ (P9).

A window onto a world no seat stands in builds one scene either way: the
endpoint's today, the session's own after. Sessions of one disclosure class
already present one mirror (`WorldImageClasses`, copied as
`session.Mirror.Presented` in `WorldPresentationCopy.Session`), and the scene
for a mirror is one residency however many windows show it
(`WorldFramePresenter.AttachSharedWindow`, keyed by the mirror). So the cost is
**one more residency per disclosure class of sessions looking at a world a
seat stands in**, while a view of it is in sight (`JudgeBySight` parks it
otherwise). For the gallery's self paintings and the debug world's session
screens that is one.

| Per added residency | Today, shared | Deferred |
|---|---|---|
| Meshes, trace geometry, tiers | Once | Once: content-keyed stores |
| Draw records and tables | None | Its own; the reading was 7,163 groups beside the world's 7,395 |
| Irradiance | None | Its own volume at the nested levels; the reading was 19 MB of hits and 12 MB of feedback beside the world's 62 MB and 48 MB |
| Shadows | None | Its own cascades; the reading was about 0.5 GB across the world's and the routed residencies' entries at 2048 texels (the 2060 now authors 1024, a quarter of that) |
| GPU per frame | One more view | The same view, plus the residency's preparation, its shadow updates, and its share of the one background budget (`WorldRenderSettings.NestedDisplayShare`), which it takes from the world's and does not add to |
| CPU per frame | None | One more emitter, program build and pack (`WorldSessionSceneEmitter`, `SdfCompositionFrameSource`) |
| Delivery on the authority | The session's stream, plus a scene-identity compare per delivery (`SettleSceneProof`) and a table compose per federation sink per tick (`RelaySessions`) | The same stream; the compare and the table are deleted |
| Mirror | One per disclosure class | The same |

When that reading was taken the route peaked at 5.74 GB against the 2060's
4.83 GB cap, with the mesh region held twice (415 MB beside 250 MB). The region
is now held once. What the route peaks at with one second scene and
content-keyed stores is the measurement that decides how soon decision 10's
lighting overlay is needed ([request 1](#verification-requests)).

**A remote viewer loses a picture until a relay exists.** A client presenting
its world from another authority's delivery holds no session stream. Today a
screen that shows the client's own world is drawn from the client's own stream
when the relayed table allows it, "so it costs no second stream and no
composition" (`WorldSessionRelay.cs:9`). Deferred, that screen shows its
fallback colour until the authority relays the session's own stream
([a hosted world on a client](../remote-content.md#the-design), decision 3,
whose step 7 is not built). The gallery's self paintings are such screens. This
is a capability a remote player has today and would lose, and it is the first
thing the owner is asked.

**Two sessions alike only by scene identity** each keep a mirror and a
residency. No world in the tree was counted for this case; request 1 counts
it.

### The owner's ruling

The owner approved deferring, in the shape its two independent reviews gave
it (owner). Fable's review is the message of `origin/review/sharing-fable`,
S1–S19, and Antigravity Neon's is the message of `origin/review/sharing-neon`,
S1–S12. The order:

1. **Fix the two disclosure defects that stand whatever is shared.**
   `WorldDisclosureClass` leaves out the policy generation, so after a policy
   edit a session can follow another's old-generation mirror (Neon S2). Far
   products are keyed by instance only, so a restricted sky can draw a
   product built from an unfiltered residency (Neon S1).
2. **Build viewer-relative windows** (Fable S19). A window authored to show
   what its viewer sees is one more camera into the residency the viewer is
   already drawn from. It needs no proof, because the viewer already holds
   that content. It keeps the gallery's mirrors, the self screens and the
   warm crossing, locally and on a remote client. The neutral engine default
   stays the session window. The standard's mirror opts in, and so does the
   gallery's (owner).
3. **Delete the proof, the stamp, the frame door and the relayed table** in
   steps 1–3 below, revised for the reviews' findings:
   - the far-product path's reads (Neon S1, Fable S17);
   - the inert `ContentAccess` guard (Fable S3);
   - the scene read set's home, now the presentation manifest's
     `SceneRows` (Fable S16);
   - the remnants both reviews list.
4. **Share immutable, view-independent products by a digest of one canonical
   input** (Neon's third option): compiled programs, static assets, the
   static trace structures and the distant shadow map. Sessions of one
   disclosure class ride one stream on the wire. This replaces "How sharing
   returns" below wherever the two differ. A product that accumulates or is
   patched in place is never shared by key (Fable S5, S11).

Before step 3 lands, the lead takes the reviews' readings:
- the deferred cost on the 2060 and the 4070 (host memory, crossing hitches);
- what a remote player sees in the gallery's mirrors today;
- the portal crossing.

The cost table above is retaken from those readings.

## The presentation guarantee

[The disclosure guarantee](../../decisions/state-and-language.md#what-is-guaranteed-and-to-whom)
states what a recipient learns from the state it is delivered. This is its
statement for what a recipient is shown:

> Every pixel, sound and kept product presented for a session is a function
> of content delivered to that session's stream inside the span it is drawn
> under, and of authored presentation that reads no world state. A product
> made for anyone else is reused for it only when that product is the same
> function of the same delivered inputs.

"Kept product" covers everything a frame reads that outlives the frame:
temporal history, irradiance and its feedback, shadow maps, reflections,
glass and caustic layers, light arriving through a portal, baked meshes and
their tiers, exports and captures. The guarantee is met when each of those is
either built from the session's own delivered content or bound by a key
computed from those inputs. A shadow cast by a body the session was not
delivered therefore cannot reach its frame: the shadow's inputs include the
body, and the session's key does not.

Wall time, GPU and memory channels stay outside it, as they are outside the
state guarantee: that a shared product was already resident is a timing
signal, not content.

Frame sharing by coverage tried to meet this by stating, per frame, which
records were read. Content keys meet it by construction: a key names its
inputs, and a session can only compute the key of inputs it was delivered.

## How sharing returns: the next leap

Deferring is accepted only with its return built straight after, as the
lead machine's next leap, not as backlog. The return has two parts, and both
must work before the lapse is closed.

1. **Content-keyed scene products** (the overlay in
   [decision 10](../streaming-and-memory.md#decision-10-a-world-is-resident-once-and-an-instance-is-an-overlay-on-it)).
   Today meshes, regions and trace geometry are keyed by
   content. The leap extends the key to every per-residency product the cost
   table above lists: draw tables, irradiance and its feedback, shadow
   cascades. Each product's key is computed from the inputs its build reads,
   as the session's stream delivered them: the static field, the placements
   and bodies the stream discloses, the lights, and the authored settings. Two
   residencies whose keys are equal bind one product; any difference in a
   disclosed input separates them. A residency keeps per instance only what
   its own state moves, which is decision 10's ruling unchanged.
   `SdfMeshAudience` and the audience door of `SdfMeshOcclusion.Stage` are the
   per-view filter this needs over a shared draw list (open question 3), so
   they stay.
2. **The session's own stream relayed to a remote viewer**
   ([remote-content step 7](../remote-content.md#the-build-order-remaining-work)).
   Step 7 as written multiplexes onto `WorldSessionRelay`, which step 3 here
   deletes. Its replacement opens a stream of the session itself from the
   authority to the client that presents the screen, ordered and cut like any
   other stream, so the client draws the screen from content delivered to that
   session. A second client watching the same screen opens its own stream
   unless the two sessions share one disclosure class, which
   `WorldImageClasses` already decides on the authority.

**The lapse closes** when both of these hold, on the RTX 4070 and the 2060:

- the residency census (verification request 1) shows no draw table,
  irradiance volume or shadow cascade held twice for residencies whose keys
  match;
- a remote viewer's self-view screen draws its session again.

**How it is proven.** Each content key is a silent invariant: a missing
input in a key shares a product across a disclosure difference. Each key
gets an adversarial review by a family other than its author's, and a law
that changes one disclosed input and finds the key changed. Running cannot
show this, so the law outlives the rewrite.

## Summary

- **The invariant shrinks** to the chokepoint's own: content travels with the
  span it was delivered in, and a session's picture is made only from records
  addressed to that session.
- **What is deleted:** the proof (`WorldSceneProof`, `WorldSceneShare`,
  `WorldProofStart`), the frame stamp (`WorldFrameDelivery`,
  `WorldFrameStamper`), the frame door (`WorldScreenBinder.FramesShared`), the
  relayed table (`WorldSessionRelay`, `WorldRelayedSession`), the scene
  identity (`WorldDisclosureImages.SceneIdentity`), the join of an endpoint's
  scene (`WorldFramePresenter.AttachWindow`) and the home view. Five whole
  files of 799 lines and one test file of 118; the names they define appear
  on 254 lines of 48 source files and 47 lines of 14 test files
  (`grep -rE` over `src` and `tests` for the names listed in
  [step 2](#implementation-steps)).
- **What is kept:** `WorldImageClasses`, which makes sessions of one
  disclosure one stream on the authority, and one residency per presented
  mirror.
- **What it does not settle:** four findings are defects whether or not
  anything is shared (B4, B8, P6's cadence, P10), and each keeps a step.
  One window in `WorldImageClasses` was found on the way and has
  [a step](#implementation-steps) and [an owner](#open-questions-and-their-owners).
- **How sharing returns:** by content key, as decision 10's overlay. A
  residency whose static scene and lighting inputs equal another's binds the
  other's tables. Nothing there asks whether two streams are alike.

## The invariant

> A frame drawn for a session reads one mirror: the one the authority feeds
> for that session. Everything kept from that frame carries the span of that
> mirror's stream, and is readable only while the span is current for the
> route that reads it.

"The mirror the authority feeds for a session" is the session's own
(`WorldSessionMirror`, fed by its `WorldSessionSink`), or the mirror of the
leader of its disclosure class while `WorldImageClasses.Judge` binds it there.
Both are decided on the authority and travel its outbox in order.

The second sentence is
[the chokepoint's invariant](withdrawal-chokepoint.md#the-invariant) unchanged.
The first replaces its part 7 and the coverage design.

## The one enforcer

A session view has one way to obtain a residency, and it takes only the feed's
mirror:

- `WorldScreenBinder.SessionResidencyOf`, for a session alone on its mirror;
- the scene of a mirror several feeds present
  (`WorldFramePresenter.AttachSharedWindow`), grouped by reference equality of
  `SessionFeed.Mirror` in place of the proof's scene identity.

A feed's mirror comes only from the collect's copy of
`WorldObservationSession.Mirror.Presented`. After steps 1 and 2 no value
reaches the binder from which another scene could be chosen:
`WorldObservationAdmission.Proof` and `Window` are deleted,
`WorldSessionRoute.Settle` takes no endpoint, and `SessionFeed.Home` does not
exist. A new caller has nothing to construct a shared view from, which is the
same kind of enforcement the chokepoint lists for a residency and its route.

On the authority, `WorldImageClasses.Judge` is the only place a mirror is
bound to a stream that is not its own.

## Where the guarantee stops

- **One frame.** A cut that ingress accepts after a frame latched takes effect
  at the next latch, as the chokepoint already says. The latched frame reads
  only its own stream's mirror, so it shows nothing its session was not
  delivered.
- **A follower leaving its class.** *(Reasoned from the code, not run.)* When
  `Judge` unbinds a follower, or closes a class because its leader's class
  moved, the record is replayed in order (`WorldImageRecord.Apply`), but the
  presentation learns which mirror a feed presents only from the next collect
  (`WorldPresentationCopy.cs:195`), and the leader's mirror goes on applying
  the leader's stream in place. A frame prepared between the unbinding and the
  collect reads the leader's mirror for the departed session. The route does
  hold the leader mirror's delivery span, and a class change does not end it.
  Step 4 closes this to one frame; closing it exactly is
  [open question 1](#open-questions-and-their-owners).
- **A residency reused across a cut.** A picture rendered under a new span can
  be drawn from content delivered before it until the chokepoint's step 4 (the
  mirror per span and the holder per route) lands; `ContentAccess` covers it
  until then. Nothing here changes that.
- **Products shared by content.** That a mesh or a trace geometry is already
  resident is a timing channel, as the chokepoint already places outside its
  guarantee.
- **What a stream is delivered** is the disclosure plan's, and that a
  disclosure class names everything a composition reads is review's
  ([hazards](../../development/hazards.md#silent-invariants)).
- **Verified:** nothing was run. Every claim about behaviour is from reading.

## The findings, one by one

The citations were read on this branch. "Removed" means the code the finding
is about is deleted by the step named, so the finding has no subject.

### The earlier findings (B1 to B9)

| # | Finding | Against the smaller design |
|---|---|---|
| B1 | A copied relay proof authorizes a newer image after withdrawal | Removed (step 3). The table the socket publishes beside the mirror (`WorldRemoteAuthority.cs:1139`) and the proof the collect copies (`WorldPresentationCopy.cs:175`) are deleted, with the door that read them (`WorldScreenBinder.Availability.cs:274`). The same shape survives once, in the class binding, and is listed above |
| B2 | The latest applied record does not date every input | Removed (step 2). No frame is dated (`WorldFrameStamper.cs:89`). A frame reads its own stream's mirror, every endpoint of which was delivered to its session |
| B3 | Attach puts the previous stamp on newer state | Removed (step 2). `AttachSink` settles no proof (`WorldDocument.Delivery.cs:95`), so a primer built from the live world (`:100`) is only a primer, composed through the attaching recipient's own view |
| B4 | The sampler refuses a same-tick snapshot | Half removed. `m_sessionImageOwed` goes with the table (`WorldFederationProjectionSink.cs:566`). The rest is a defect on its own: `TryProject` throws when `snapshot.Tick <= m_lastObservedTick` (`WorldProjectionSampler.cs:174`), a paused edit emits at the tick the world stands at (`WorldTick.Step.cs:890`), and `TakeCut` (`WorldFederationProjectionSink.cs:264`) leaves the sampler's history. Step 5 |
| B5 | A relayed window stays paused when its session is admitted while idle | Removed (step 3). No table is owed after `SettleIdle` (`WorldInstanceHost.Waves.cs:268`) or after `ObservingSites` is assigned (`WorldInstanceHost.ScreenSessions.cs:295`) |
| B6 | A paused restore leaves the boot client waiting | Removed (step 2). Nothing waits on the boot client's revision (`WorldClient.cs:1430`); a home view no longer exists. The restore's lone definition (`WorldPersistence.Checkpoint.cs:729`) is then a liveness matter for the boot view alone, read in request 3 |
| B7 | `Within` trusts its caller for stream identity | Removed (step 2) with `WorldSceneShare` (`WorldSceneShare.cs:212`) and the binder's `Names` test (`WorldScreenBinder.Availability.cs:297`) |
| B8 | Input history survives the prediction reset | Stands; nothing shared is involved. Step 6, as P10 corrects it |
| B9 | `WorldSceneProof.Close` and a forwarding wrapper | Removed (step 2): the type (`WorldSceneProof.cs:34`), and `DiscloseToReplica` (`WorldSessionSink.cs:353`) becomes a call of the cursor |

### The coverage design's review (P1 to P11)

**P1. `Capture` reads the mark and the content separately.** Removed. There is
no mark. A frame's reads of the document, the state mirror and the body image
(`WorldRoutedScene.cs:340`, `WorldSessionMirror.cs:666`) may still straddle a
delivery, and every value they return was delivered to the session they are
drawn for, so the straddle is a picture question and not a disclosure one. The
finding's requirement, a committed capture version, is what sharing would owe
if it returned by coverage; returning by content key does not owe it.

**P2. `Snapshot − 1` is not the endpoint's source record.** Removed. No floor
exists, and no baseline is certified. Prediction, which the finding asks to
bind to its own recipient or keep out of shared frames, is only ever a seat's
own view of its own stream.

**P3. Emitted programs and mesh stand-ins carry provenance the composing
revision misses.** Removed as a run question. A program and a stand-in belong
to one residency, which belongs to one mirror, so their provenance is the
route's span. What remains is the chokepoint's mesh fence (its step 7): a
stand-in baked under one span must not be drawn under the next. The coverage
design left that as its question 7; it is the chokepoint's step and needs
nothing from here.

**P4. Coverage must withdraw a standing and an incarnation.** Removed. No
standing exists: `SharesAuthority`, `SharesContent` and the audience overlay's
home view are deleted (step 1). An observation replaced at one screen index
(`WorldInstanceHost.ScreenSessions.cs:714`) is a new stream with a new sink,
which the chokepoint already treats as a new span, and the run comparison that
could not tell the two apart (`WorldSessionRelay.cs:119`) is deleted. A viewer
binds no claim, so "own access derived from the actual recipient binding" is
the collect's `Presented` copy and nothing a caller chooses.

**P5. `Settle` needs a committed outer boundary.** Removed. No `Settle` door is
added and the hub's four delivery methods stay as they are. The coverage design's
questions 2 to 4 (a document before simulation, every input to coverage
reaching `Settle`, `Settle` inside a drain) dissolve. The review's correction
stands as a fact for whoever next touches the drain: `FinishTick` builds or
resumes the snapshot before it delivers the pending document
(`WorldTick.Step.cs:578`).

**P6. Federation must settle against the wire image it sent.** Removed for
coverage: no addition waits on an accumulated snapshot. Its second half is a
defect on its own and joins B4 in step 5: `Accumulate` adds a paused
emission's `StepTicks`, which `WorldTick.Step.cs:890` fills with the last
step's width, so making a same-tick snapshot due would count time that did not
pass.

**P7. Cues need their own audience and lifetime.** The lead's ruling put cues
under the coverage claim; its subject is removed. A cue reaches a session's
effects only from its own stream's queue, admitted for that recipient
(`WorldTick.Cues.cs:16`), and what it becomes lives in that mirror's span. A
run can no longer end inside a span. One residue: a class follower presents
its leader's cue queue, which is right only if cue admission reads nothing of
a view beyond what its class witnesses
([open question 2](#open-questions-and-their-owners)).

**P8. A run's end must invalidate retained output in the same span.**
Removed. Without runs, the only lifetime a route's products have is the span,
and the built parts of the chokepoint end them with it: the route label built
from spans (`WorldScreenBinder.Availability.cs:202`, `:359`), the withdrawal
reset, and the presenter's owed replacement. `SdfWorldResidency.RefusePackedFrame`
loses its one caller and is deleted with the door.

**P9. Question 6 compares two equivalence rules.** Settled by keeping one.
The authority's class (`WorldRecipientView.cs:75`, judged at
`WorldImageClasses.cs:59`) is the only rule under which two sessions present
one mirror. The presentation's grouping by scene identity
(`WorldScreenBinder.Session.cs:272`) is deleted, and feeds group by the mirror
they present. The lead ruled that the cases the grouping reaches and the
classes do not be counted before the grouping is deleted. The case is exactly
the one P9 names: two sessions that differ on a row no scene reads. They keep
separate mirrors and residencies and share meshes by content. Request 1
counts them in the debug world; if the count is material, the answer is a
class keyed by what a scene reads, decided on the authority, not a comparison
in the presentation.

**P10. The prediction ring must gate all reads.** Adopted; step 6. The
submission captures the endpoint, the delivery span, the entity address and
the clock basis before it queues the intent, and the ring and its clock are
reachable only through a binding that checks that tuple. `Count`, `At` and
`TryFindSent` (`Puck.World.Client/WorldSeatPrediction.cs:84`, `:143`, `:155`)
stop being public on the ring.

**P11. The cost and the landing checks.** Adopted. The cost is counted
[above](#what-deferring-costs) by residency, with the carrier count that sizes
it. The checks below follow the review's three kinds: name searches for
deletions, device-free ordered-delivery checks for the two protocol steps, and
offscreen or windowed runs, which are the lead's, for what a residency drew
and what reached the display.

## Implementation steps

Each step builds, and its check is a search or a build. Steps 1 to 3 are one
push, because the proof's writer, its copy and its reader cannot stand
without each other. Steps 4, 5 and 6 are independent of it and of each other.

1. **Every session view draws its own mirror.** In
   `WorldScreenBinder.SettleSessionRoutes` a feed never becomes a home view and
   never joins an endpoint; `GroupSharedScenes` groups by `SessionFeed.Mirror`.
   *Deletes:* `SessionFeed.Home`, `Audience`, `FrameShared`, the `Judged`
   members and `DoorRefusal`; `FramesShared`, `FrameShared`,
   `CoversDrawnFrames`, `DescribeFrameDoor` and `DrawnResidencyOf`; the
   endpoint branch of `WorldSessionRoute.Settle`;
   `WorldFramePresenter.AttachWindow`; `WorldSessionAccess.Everything`;
   `SdfWorldResidency.RefusePackedFrame`; the binder's audience overlay
   (`OverlayAudienceOf`, `SetAudienceOverlays`, `WorldAudienceOverlay`).
   *Check:* none of those names in `src/`; `WorldSessionRoute.Settle` has no
   `WorldAuthorityEndpoint` parameter; `Puck.World.Presentation` builds.
2. **The proof and the stamp.** *Deletes:* `WorldSceneProof.cs`,
   `WorldSceneShare.cs` (with `WorldProofStart` and `WorldFrameDelivery`),
   `WorldFrameStamper.cs`, `WorldDisclosureImages.SceneIdentity.cs`,
   `SettleSceneProof`, `CloseSceneProof`, `WorldSessionObservation.SceneProof`,
   `WorldInstanceHost.ShareOf`, `WorldObservationAdmission.Proof` and `Window`,
   `WorldRecipientView.SceneIdentity`, `ReadsSceneInputsWhole` and
   `FirstSceneRowWithheld`, `WorldServer.WholeSceneIdentity`, the frame
   settings' `Delivery` member, `SessionProofLawTests`, and the image revision
   on `WorldClient` and `WorldSessionMirror` if `puck references` shows the
   stamper was its only reader. `DiscloseToReplica` becomes its cursor call.
   *Check:* none of those names in `src/` or `tests/`; `Puck.World.Server`,
   `Puck.World.Client` and `Puck.World` build.
3. **The relayed table.** *Deletes:* `WorldSessionRelay.cs`,
   `WorldFederationResponse.Sessions` and its codec case,
   `WorldRemoteAuthority.m_sessions` and `RemoteSessions`,
   `WorldFederationProjectionSink.RelaySessions`, `m_sessionsSent` and
   `m_sessionImageOwed`, and `RelayedSessionToken` and `Relayed` in
   `WorldPresentationCopy`. A remote viewer's self screen shows its fallback,
   `world.nesting` says its session's stream is not relayed, and
   [open items](../open-items.md) names remote-content step 7 as its cause.
   *Check:* none of those names in `src/`; `Puck.World.Server` and `Puck.World`
   build.
4. **A class's tenure is on the route.** A follower's mirror mints a
   `DeliverySpan` when `Follow` is replayed and ends it when `Unfollow` or the
   class's `Withdraw` is, and `WorldScreenBinder.WalkRoute` visits it. A frame
   latched after the unbinding then refuses the leader's mirror without
   waiting for a collect, and everything kept from the leader's mirror for the
   follower ends with the binding.
   *Check, device-free, beside `StreamGenerationLawTests`:* a follower is
   unbound and its leader is then delivered a record; a latch taken after the
   unbinding finds the follower's route ended. This is an interleaving a run
   cannot show.
5. **The sampler.** A snapshot at the tick last observed is accepted in record
   order; cadence is charged only for ticks that elapsed, so a paused
   emission passes no step width; the sampler's history and accumulated work
   are one per-generation value that `TakeCut` replaces.
   *Check:* `TryProject` has no throw on an equal tick; `TakeCut` assigns one
   field for that state; `Puck.World.Server` builds.
6. **The seat.** P10's binding. *Check:* `Count`, `At`, `TryFindSent` and the
   clock are not public outside the binding type; `Bind` no longer resets the
   clock itself.
7. **Documents.** Replace part 7 of the chokepoint, its "every proof holds
   from a record", its enforcement row and its step 6; the three paragraphs of
   [observation and display](../../architecture/worlds.md#observation-and-display)
   on proofs, the relayed table and joining a destination's scene; "a window of
   the world the presentation draws" in decision 10, which reopens; the
   session cut lab's fifth check; and the `world.screens` door readout. The
   hazards row for `WorldImageClasses` gains the tenure span as its enforcing
   place. *Check:* `puck docs links`.

Steps 1 to 3 change a trust boundary by removing a door, and step 4 adds one,
so each takes an adversarial review by another family.

`SdfMeshAudience` and the audience argument of `SdfMeshOcclusion.Stage` lose
their only use in step 1. They are a per-view filter over one residency's
draws, which is what decision 10's overlay needs. Whether they are deleted now
or kept for it is [open question 3](#open-questions-and-their-owners).

## Verification requests

For the lead. None was run by this lane.

1. **The residency census, before and after steps 1 to 3.** The debug world on
   its benchmark route, settled, under the quiet lease, on the RTX 4070 and
   the 2060: `world.residency` (the count and each residency's groups),
   `host.memory peak`, and the frame statistics. *Expect:* one more residency
   per disclosure class of the debug world's own session screens, no second
   mesh region, and a peak under each device's cap. *Decides:* whether
   decision 10's lighting overlay is the next memory step, and how many
   sessions P9's case separates.
2. **The windows still draw.** Windowed, the session cut lab and the debug
   world's painting wing: each session screen shows its destination from a
   residency `world.nesting` names as its own or its class's, and a cut shows
   the fallback and then draws again.
3. **A paused restore.** Paused world, a checkpoint restored: the boot view
   shows the restored world without a step.
4. **A remote viewer.** The loopback pair: a self screen shows its fallback
   and `world.nesting` names why; no `Sessions` record is on the wire.
5. **A paused edit under a sampled observer** (step 5): the stream stays
   attached and the edit reaches the viewer.

## Open questions and their owners

1. **Closing a class departure exactly.** Step 4 leaves one frame: a frame
   latched before the unbinding can read content the leader's mirror applied
   while the frame was being prepared. Closing it means the leader's content
   after a departure goes to a new scene object, which is the chokepoint's
   step 4 (a mirror per span) with one more rule: a class that loses a member
   retires its image, at the price of a reprime for the members that stay.
   Owner: the lane that builds the chokepoint's step 4.
2. **Whether a class witnesses a cue's audience.** `CueAdmission` is built
   from the recipient's view; whether it reads anything of the view that the
   class key (the audience text and the body policy) does not name was not
   read. Owner: the reviewer of step 4. If it does, a stream whose snapshot
   carried a cue is ineligible to follow, as one carrying an input record is.
3. **The audience filter on the GPU.** Decided by the lead: keep
   `SdfMeshAudience` and the audience door of `SdfMeshOcclusion.Stage`, as the
   door decision 10's overlay is built on. Step 1 does not delete them,
   since the overlay is the planned return of
   sharing and its invariant (no view's draw list holds a draw disclosed to
   another audience) is the one the overlay needs.
4. **How much lighting a key can share.** A key that includes every
   disclosed body separates two residencies whenever their disclosures differ
   by one moving body, which in a busy zone is most of the time. The overlay
   only pays if lighting splits into a static part keyed by the static field,
   static lights and placements, and a per-instance part for the bodies.
   Whether the irradiance and shadow builds split that way today, and what
   the per-instance part costs, decides the leap's shape. Owner: the lane
   that designs the overlay, before it builds.
5. **The order.** Settled by [the owner's ruling](#the-owners-ruling): the
   viewer-relative windows land before the relayed table is deleted, so
   neither capability lapses.

## Systems considered

- `WorldImageClasses`: kept as the one way two sessions present one mirror. It
  is decided on the authority from each view's own class and ordered through
  the outbox, so it needs no statement about content.
- `SdfMeshRegionStore`, `SdfMeshLibrary`,
  `SdfMeshIrradianceScene.GeometryKey`: the content-keyed stores that hold a
  world's content once across residencies. They are why a second residency is
  an overlay and not a second copy.
- `DeliverySpan`, `DeliveryLatch` and `DeliveryLabel`: the span machinery every
  route already uses. Step 4 adds one span to it and no new mechanism.
- `WorldFramePresenter.AttachSharedWindow`: already keyed by the mirror a scene
  draws, so grouping by mirror needs no change to it.
- Coverage as ordered records with a committed capture, a certified baseline
  and a committed authority boundary (the direction its review gave) was
  weighed and set aside: it is sound in outline, and it gives every product a
  frame keeps a second lifetime inside its span, for a saving the
  content-keyed stores already make most of.
- A static whole reader (a session that reads everything by grant, so its
  standing cannot change inside a span) was weighed and set aside. No such
  grant exists, a session's standing today follows row policies and zone
  membership, and adding one would be an authored surface built to rescue a
  mechanism.
