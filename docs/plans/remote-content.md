# A hosted world on a client

Remote client play against a separate authority: input streams, pin-resolved content (`ContentResolver`, `WorldContentIndex`), manifest document delivery, remote machines (`WorldMachineTape`, `WorldMachineReplica`), relayed session windows (`WorldSessionRelay`) and disconnect leases.

## The design

The remote seat's input, admission by kind, the paused boot world and the
seat's presented prediction are recorded in
[the register](../decisions/worlds-and-federation.md#a-remote-seat-plays-as-it-plays-locally),
and one stream across a traveller's authorities in
[the world model](../architecture/worlds.md). The decisions below are what the
remaining steps build.

**Decision 1: content travels by pin.** A delivered document has no directory,
so every path in it is a label and no path from the wire is opened. One
resolver answers a pin with canonical bytes: first from the files the worlds
this process runs name under the pin (`WorldContentIndex`, derived from each
live document and never recorded, hashing the file at every read), then from
the per-user `ContentAddressedStore`, and last by a fetch through the stream's
authenticated request lane, checked against the pin and as its family's type
before it is stored. Fetched bytes are stored in that authority's own bounded
store (`WorldProjectionContent.AuthorityStore`), and the stores together are
held to a second bound, least recently used authority first
(`CacheRetention.EnforceSets`), so a hostile authority can evict only what it
sent. The fetch runs where a delivery is decoded, never on the frame thread. A
delivered font catalog is held to ceilings checked from its rows before any
font is read (`TextFontCatalogLimits.Delivered`, `FontAtlasGenerationLimits`).
Every loader that takes a directory takes the resolver for a delivered
document; `EmbedAudio` and `WorldTextCatalog`'s directory closure are deleted,
and the prototype fetch widens into a content fetch. A viewer of a machine is
sent the pin of the prepared image it runs, because a player's build cannot
compile a cartridge; since a cartridge can be swapped live, that pin is named
by the machine's subscription (decision 2), never written into the document. A
recipient cannot use a pin to read content it was not sent: every fetch
recomposes its current delivery and requires the pin there. At MMO scale a
dozen worlds in one hub share fonts, patches and cartridges by pin, held once.

**Decision 2: a machine runs on the client.** A machine is a function of its
content and its inputs (`WorldExtensionReplayPolicy.Recomputed`), so the client
runs it from the same inputs instead of being streamed its picture. For each
authority tick, a recorder that wraps the machine host where the World is
composed, and implements its whole interface, sends every call that changes a
machine in order: the step with each screen's whole pad lane, hardware writes,
committed operations such as a cartridge swap, and link and screen
reconciliation. A restore or a document install that changes the machine
declarations ends the record and starts a new image. A viewer starts from an
image captured at a tick boundary (`WorldMachineCheckpoint`) and named by pin,
shared by viewers who start within a short window and authorized by the
subscription, not the document. The unit watched is a machine and everything
cabled to it; a coupled pair is captured as one unit at the barrier it steps
at. A client subscribes while one of its screens is in sight
(`WorldPortalVisibility`) and lets go after a linger the viewer's nested-view
table authors. The client builds a second machine host for the delivered
world, stepped on the queued-machine workers, never the frame thread, and its
sound comes with it. The authority sends a digest of each watched machine's
state every few seconds; a difference takes a new image, is counted and
narrated, and is an engine defect. **Disclosure is authored per machine**: run
from its inputs (the default; only while the client's delivery carries the
declaration and every cabled member may also be run), shown as pictures
(frames and timestamped sound encoded once on the authority for every viewer,
step 9), or not shown. A device's quality table caps how many machines a view
runs at once; a machine past the cap shows its last frame. Predicting a
player's own presses at a remote cabinet belongs with the seat's own-body
prediction and is not part of this work.

**Decision 3: a window's world is relayed by the authority that owns the
screen.** What a screen shows is what its world's authority was admitted to
see, and who may look at it is that world's decision, so that authority serves
the stream. A client asks, over the connection it already holds, to observe a
screen by its place (a screen index or a sky layer's name, chained for a window
seen through a window); the authority checks that the client's current
delivery carries that screen with a session source and subscribes it to the
session's relay. A relay is always a projection, never the document. The
owning authority keeps one sink per session scene
(`WorldFederationProjectionSink`) that encodes each record once for every
subscriber, with a retained primer for late joiners, and relayed records ride
the client's one observation stream, tagged by relay, adding no connection
(`WorldPeerHost.MaximumFederationConnections`). A fetch for a relayed world's
content names its relay and is checked against the relay's projection. Two
screens share a relay only when the authority's own audience key
(`WorldDisclosureImages.Audience`) says their sessions are composed for one
audience; the key never leaves the authority, and the client never compares
content to decide sharing. A client opens a relay while the glass is in sight
within the nesting depth (`WorldViewGraphHost.PortalSightOf`) and closes it
after the same linger; a headless client opens them unread so a run without a
GPU can count them. A destination on another authority is reached by
forwarding the request along the session's route with a tier ceiling and a hop
limit (`IWorldForwardedAuthority.StreamProjectionAsync`). A screen whose
destination depends on who looks is the multi-seat design's item. If the
owner's egress ever bounds a hub, a short-lived voucher letting the viewer
attach to the destination directly as a reader of the same session is the
answer, waiting for a measurement that asks for it.

**Decision 4: the document travels as a manifest.** Built at member granularity
(`WorldDocumentManifest`): every root member by its digest, small or
changed-since-load members inline, the rest fetched by digest, assembled over a
document the recipient already holds, read through the untrusted reader and
validated as a delivery (`WorldDefinitionValidator.TryValidateDelivered`, which
compiles no rule and opens no voice set). Reservation answers and route
descriptions carry no document, so one door, the delivery cursor, carries a
document to a recipient. Two parts are open: a member is not split by row, and
the authority sends the whole manifest each time rather than the changed
entries. An author's live edit should cost each viewer the rows that changed
([replication's decision 9](replication.md#decision-9-documents-and-checkpoints-as-records)).

**Decision 6: the lease after a lost connection.** An admission row gains a
`lease`: how long a stream's last delivery stays showable after its connection
is lost, the author's statement of how stale a view of their world may be. The
engine's default is none. It travels once with the stream's admission and never
changes; the observer's transport waits that long on its own clock before
closing the span (`WorldRemoteAuthority.CloseObserved`, the one caller that
closes a span for a loss), reconnecting throughout. A lease covers only
silence: any word from the authority (a terminal cut, a projection
invalidation, a new session's first record, a refusal on reconnect) ends it at
once, and an authority that revokes a credential or refuses a disclosure sends
a terminal cut before closing the connection. A relayed window's lease is the
shorter of the owning world's and the destination's. Machine frames and text
atlases made from delivered content are owned by the holder of everything
built from a stream's scene ([the withdrawal chokepoint](disclosure/withdrawal-chokepoint.md)'s
part 3), so a cut discards them with the residency; until that holder exists,
the screen binder's per-session objects own them.

| Invariant | Enforced by |
|---|---|
| No path from the wire is opened | A delivered document has no directory, and the loaders take the resolver |
| Fetched bytes are the pinned bytes | The resolver hashes before it uses or stores |
| A pin grants no access | The fetch door recomposes the recipient's current delivery |
| Every change to a machine is recorded | The recorder is the only machine host the simulation holds |
| A client's machine matches the authority's | The periodic digest; a difference takes a new image and is counted |
| A machine's image and inputs go only to a recipient delivered its declaration | The one door that opens a machine subscription reads the recipient's current delivery |
| A window's world goes only to a recipient delivered the screen | The one relay request handler, and the sink's `isCurrent` test at each delivery |
| Two screens share a relay only on the authority's word | The authority's audience key, which never leaves it |
| A document reaches a recipient through one door | Reservation and route answers carry no document |
| A span closed for a loss is shown at most its lease | One caller closes for a loss, with the lease fixed at admission |

Three hold by review only, and the build names each in the code it touches: a
new machine host member whose recorder half forwards without recording (caught
later by the digest), a new family of content row (which owes a pin), and a new
kind of arrival (which owes a place in the admission row's list of kinds). The
guarantee stops at a client keeping what it was sent (a document, a machine's
memory with its picture, a window's world), at time (a client's machines and
windows lag by the delivery's delay, and a leased view may be stale by its
lease), and at what a stream is delivered, which is
[the disclosure plan](disclosure.md)'s.

## The build order (remaining work)

- **Step 2 follow-up:** a seat of an authority in another process now sends at once when its devices moved, rather than waiting for the next delivery (`WorldSeatInput.HoldsUnpublished`, read by `WorldClient`'s submission). Still to do: test pause under a held stick on the headless pair, and re-read the push lengths with a counter of the ticks between a stick movement and its applying tick (before the immediate send, a remote seat's push moved its body about nine ticks' worth per ten on a headless pair).
- **Step 3 remainder (content by pin):**
  - Move machine content onto pin resolution through `ContentResolver` (removing inline cartridge bytes from machine replica images).
  - Have directory-loaded documents read pinned rows through `ContentResolver` too (taking no directory path) and rename `WorldProjectionPrototypeFetch` to a general content-fetch name.
  - Verify delivered text rendered on a windowed host.
  - *Check:* with the debug world staged, on the client `world.nesting` reports that the world's text resolves, and a counter reads content found in the package, found in the store and fetched, with no fetch when both processes boot one package.
- **Step 4 remainder (row-level manifest):** document delivery by row rather than by root member is [replication's step 4](replication.md#the-build-order), which carries this step's check.
- **Step 6 remainder (machines):**
  - Replace inline cartridge bytes in `WorldMachineHost.BeginCaptureReplica` with content pins resolved through the client store.
  - Add per-viewer sight subscription (`WorldPortalVisibility`) so only watched machines relay.
  - Capture live coupled machine links as a unit instead of sending `Unavailable`.
  - *Check:* on the client `world.nesting` shows each machine screen with its source and no fault; counters read one image per watched unit, and replayed steps equal to the authority's for the same span; digest differences read zero across a run in which a pad is pressed at a cabinet; a cartridge swap on the authority shows on the client's `screen.state`; a machine authored as not shown opens no subscription. The pad press, the cartridge swap and the windowed look are still to run on the loopback pair.
- **Step 7 remainder (cross-world windows):**
  - Multiplex cross-world session relays (a second sink on the destination authority over the traveller's stream) and sky layers onto `WorldSessionRelay`.
  - Filter the session table to screens whose placement the recipient's projection actually carries.
  - *Check:* on the client `world.nesting` lists each painting's session with its destination; relays opened equal the distinct scenes, and the authority's connection count does not rise when a relay opens; a second client watching the same painting adds no composition on the authority, counted; revoking the traveller's sight of a screen ends its relay with a terminal cut, counted; a creation only the destination names is fetched through the relay. The windowed look, the second client and the revocation cut are still to run.
- **Step 8 (disconnect lease):** keep the client's mirror live across brief transport silence up to the authored lease without withdrawal; replace the stream seamlessly on reconnect within the lease; withdraw immediately on expiry or an authority terminal revocation cut. *Check:* with the authority's listener stopped for less than the lease the client's mirror keeps its delivery, and for longer it is withdrawn; a reconnection inside the lease replaces the stream without a withdrawal; a credential revoked on the authority withdraws the client's mirror at once.
- **Step 9 (machines shown as pictures):** encode frames and timestamped audio once on the authority for machines authored `remote: Pictures` (or unable to checkpoint/replay deterministically) and stream to all watching viewers with zero extra encodes per viewer. *Check:* a machine authored that way shows on the client with no image or input record sent, counted; a second viewer adds no encode.

Order: step 8 needs step 7, and step 9 needs step 6.

## Beside the steps

- [high, M1] **What a visitor to the official world cannot yet work.**
  Visitors have Control over the toybox decks, the shape displays' consoles
  and the game stations' tables (`galleryVisitorControls` in
  `worlds/gallery/building/root.puck`) and every rental handheld's screen; the
  portals' panels join once the library is wired (`panelControls` in
  `worlds/standard/panel.puck`).
- [high] **Cross-machine `gallery-quick` prediction and authority clock
  lag.** A Steam Machine seat against a 4070 authority serving
  `worlds/gallery/gallery.puck` (`puck benchmark serve`, `--pair-bundle`):
  every correction lands in the carriers, every restore is inexact, and the
  authority's clock falls behind the seat's. Fix prediction and clock sync
  until the counters hold on the route with `--remote`.
- [high, M1] **A loopback join of the gallery root** (the Steam Machine's
  client/server work) showed four red steps. Two have fixes no live join has
  confirmed yet: a remote human now arrives at the world's seat spawns rather
  than its origin, and the client draws the gallery once its routed scene has
  baked, now that its own boot world's residency parks like any other. Driving
  still moved the remote body almost nowhere, and a plain `--connect` without
  the namespace was refused. The self-admit work left filtered mesh runs
  composing before admission, a workaround owed its proper fix. Beside it, the
  wire-records work waits on the lead's verification runs: a headless boot of
  the gallery root, a checkpoint round-trip state hash
  ([code size](code-size.md)'s step 3) and own-body prediction over a remote
  seat.
- [high, M1] **A player's seat in the hosted world, seen on the deployment.**
  A closed rewind group admits a signed-in party as a guest
  ([decision](../decisions/worlds-and-federation.md#a-closed-rewind-group-admits-players-as-guests));
  `WorldReleaseCutoverLawTests.AClosedGroupAdmitsAPlayerAsAGuestAndARestoreEndsIt`
  shows it in one process. Check: the RTX 2060's player install joins the
  hosted authority (play.puck.byteterrace.com, port 7825) and its body
  arrives. That deploy resets the hosted store.
- [medium] What the guest design leaves unbuilt:
  - a client whose issuer replaces its root mid-run must restart
    (`IssuedKeySigningOracle`); the boot authority needs to take a new
    namespace in place. Check: a client survives a root replacement;
  - what a hosted world's rules write on a guest's identity copy ends with its
    body; progress outliving a visit needs a record the group owns and
    restores;
  - a restore taken after a guest walked on rests on each row ending what it
    holds by the traveller's origin, which no law runs. Check: hop the guest
    before the capture, and both restored rows hold no guest and no
    forwarding route;
  - a world in another process that retires a traveller's body tells upstream
    worlds only when one next asks (`WorldFederationRefusal.TravelerUnknown`,
    `WorldInstanceHost.RetireUnheldRoutes`). Check: a route to a traveller
    retired two hops away is gone without a client asking twice;
  - a presence or retire word for a route whose next hop is unbound is dropped
    (`WorldDeferredForwardedAuthority.SetPresence`). Check: it reaches the
    next hop when it binds;
  - an open world answers a retired traveller `RouteUnknown`, and only a
    closed group answers `SessionEnded`, which brings a seat home
    (`WorldInstanceHost.ReturnSeatHome`). Decide whether an open world ends
    the route the same way, and show the seat comes home;
  - a refusal queued after the seat came home and joined again is closed by
    reading only (`WorldInstanceHost.ReturnEndedSeats`). Check: a law holds a
    route's refusal until the seat follows a new traveller;
  - crash recovery redoes arrivals from the crossing log and no retirement
    between them, so two arrivals with a retirement between redo as two
    bodies. Check: read `WorldInstanceHost.RecoverCrossings` against such a
    tail, and log the retirement if the redo cannot infer it.
- [medium] A benchmark route's `pose` step is a teleport a visitor's Drive
  grant allows (`WorldCommand.SnapPose` passes the Drive check). Decide
  whether a visitor row can withhold it: the grant vocabulary cannot say
  "drive, but never pose".

## Open questions

- Confirm which debug-world machine engines cannot checkpoint or differ across CPUs (step 6).
- Pick the picture stream codec from existing recording codecs by measured cabinet bytes (step 9).
- Decide in [disclosure](disclosure.md) whether a disclosed replica carries rules whose reads are withheld.
- Confirm whether `observe all` on a visitor admission row is refused at validation or governed by `kinds`.
- Run the windowed capture set (press, cabinet, chess screen, gallery painting) and remote frame-bar leg ([benchmark](../development/contributing.md#frame-verdicts)).

---

[Plans](README.md) · [Multi-seat client](multi-seat-client.md) · [Replication](replication.md) · [Open items](open-items.md#transfers-federation-and-server)
