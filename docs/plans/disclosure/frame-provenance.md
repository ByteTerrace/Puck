# Frame provenance

A window may draw a session's picture from a scene another stream feeds (its
world's own replica, a shared scene's lead, a stream relayed from another
process) only while the authority says that stream's picture is the session's.
[The withdrawal chokepoint](withdrawal-chokepoint.md#every-proof-holds-from-a-record)
built that as a proof with a range and a frame stamp, compared at the frame
door. Four review rounds each found a race in it, and the fourth found nine
(B1 to B9 below). This memo replaces the approach. Nothing here is built.

## Summary

- **The shared cause.** A proof is taken at one moment and the state it vouches
  for is read at another. The proof is copied on the pump, the frame is read on
  the frame thread, the relayed table is published by the socket beside the
  mirror it describes, and the stamp dates a frame by the newest record its
  mirror applied, not by the oldest content the frame can read.
- **The change.** There is no proof object to copy. Who else a stream's picture
  may be drawn for is a record of that stream, applied by the reader through
  the same door as its content and published with it as one value. A frame's
  inputs and its provenance are captured in one call, by the reader that holds
  both. The frame door asks the reader's current value one question.
- **What it deletes.** `WorldSceneShare`, `WorldProofStart`, `WorldSceneProof`,
  `WorldFrameDelivery`'s ticks and lag mark, the run ordinal on the wire
  (`WorldRelayedSession.Since`), the image a new run forces
  (`m_sessionImageOwed`), the table field the socket publishes on its own
  (`WorldRemoteAuthority.m_sessions`), and every per-sink `SettleSceneProof`
  call.
- **What it costs.** One struct publication per applied record, one read of it
  per capture, and a table compare per authority settle. No steady allocation.
- **What it does not settle.** Seven questions need a run or a wider read; each
  has [an owner](#open-questions-and-their-owners).

## The invariant

Three terms.

- A reader's **image** is everything it holds of one stream: the document, the
  values, both pose endpoints of every body, the solid sizes.
- A stream's **coverage** is the authority's statement of which other sessions
  that stream's image is also the picture of, and how fully.
- A **run** is an unbroken stretch of one stream's records over which one
  session stayed covered. It is named by the ordinal of the record that opened
  it.

The invariant:

> A frame is drawn for a session other than its stream's own recipient only
> while the reader that fed the frame holds an open run for that session, in the
> generation the frame was read in, that opened at or before the oldest record
> whose content the frame can read.

Three facts make it checkable without comparing two moments.

1. Coverage is a record of the stream it is about. The reader applies it in
   order with content and publishes both in one value, so no reader ever holds
   a newer image under an older coverage.
2. The authority sends a coverage record that takes a session away ahead of the
   first content the session may not see, and one that adds a session only
   after the last record that completes the image it is true of. Take away
   early, add late.
3. The reader, not the authority, numbers a run: the ordinal of the coverage
   record that first showed the session after any record that did not.

## The types

Names are for what each piece is; an implementer may choose better ones.

### The mark, published once per record

`WorldImageMark` is a small struct each reader publishes after it applies a
record's content:

| Member | Meaning |
|---|---|
| `Stream`, `Generation`, `Open` | The span the image belongs to. |
| `Head` | The ordinal of the latest record applied. |
| `Snapshot` | The ordinal of the latest snapshot applied. The previous pose endpoint was current until just before it. |
| `HistoryCurrent` | Whether every body's previous endpoint equals its current one, so the image holds no history older than `Head`. |
| `Composing` | The reader's composing revision, which moves when what a program is emitted from moves. |
| `Opened` | The ordinal of the latest coverage record that opened any run. |
| `Coverage` | The coverage table in force: an immutable object, each shown row with the ordinal its run opened at. |

`WorldImageMarks` is the one publisher, held by `WorldSessionMirror` and
`WorldClient` alike. It replaces both `Applied` methods and both `Revision`
properties. It publishes through `PublishBuffer<T>`, the existing latest-value
handoff, so a write copies one struct and a read takes one interlocked
increment, a copy and a decrement.

A span that ends publishes a mark of the next generation, with `Head` zero and
empty coverage, before the reader drops what it held, as `Withdraw` zeroes the
revision first today.

### The read, captured once per frame

`WorldImageRead` is what a frame reads a world through. `Capture` on the reader
is the one way to make it:

1. read the mark;
2. take the document reference, follow the state mirror, and take the body
   image (`CaptureBodyImage`), as `WorldRoutedScene.Follow` does today in
   three separate steps;
3. fix the interpolation fraction for the frame;
4. return the inputs with their `WorldFrameProvenance`.

The provenance holds the publisher it came from, the stream and generation of
the mark, and one ordinal, the **floor**:

- `Head`, when `HistoryCurrent` holds or the fraction is one, so no previous
  endpoint is read;
- `Snapshot - 1` otherwise.

Why reading the mark first is enough: the reader publishes a mark only after it
applied the record's content, and within one generation content only moves
forward. Everything taken in step 2 is therefore at least as new as the mark
says. Content newer than the mark is handled at the door, below.

The poses a frame blends are read from the body image with the fraction the
read fixed. The live per-field getters (`PresentedPosition`,
`InterpolationAlpha`) leave the surface a scene can reach, so a scene cannot
blend a pose it did not capture.

A frame whose program was emitted by an earlier capture keeps that capture's
provenance. The newer capture confirms it, raising its floor to its own, only
when the two marks carry the same `Composing` value: nothing a program is
emitted from moved in between.

`WorldFrameStamper` shrinks to that bookkeeping: the provenance of each
emission not yet superseded. It holds the previous provenance object while the
generation stands and `Opened` is not past its floor, so a steady frame
allocates nothing. A lower floor is still true, only stricter.

### The claim, held by a viewer

A viewer holds a `WorldCoverageClaim`, minted only by a publisher:
`marks.Own()` for a view of the reader's own recipient, or
`marks.Claim(key, standing)` for a session the stream may cover. The key is
the name the stream's authority knows the session by: the session stream's own
random identity inside the authority's process, the screen index on a relayed
stream.

The frame door is one method, `claim.Covers(provenance)`:

1. the provenance came from the claim's publisher (a reference the caller
   never sees);
2. the publisher's mark now is open, in the provenance's stream and generation;
3. an own claim passes here; otherwise the mark's coverage now shows the key at
   the standing asked, in a run whose opening ordinal is at or below the floor.

`WorldScreenBinder.FramesShared` calls it for the frame the residency captured
and the frame its tables hold, as it calls `Covers` today.

Why one read of the mark is enough. A run is named by the ordinal that opened
it. If the mark now shows a run that opened at or below the floor, that run has
been open over every record from the floor to now, and the frame's content was
read from records in that range. If a record took the session away and newer
content followed, the run is gone, and a later run opened above the floor.

### Coverage on the authority

`Compose(server, stream)` on `WorldImageCoverage` is the one composer. Given the
view a stream is composed through (none for the authority's own fan-out), it
lists each session whose picture the stream's is: whole, whole but for the
placements its disclosure varies, or withheld with a reason. It unifies
`WorldSessionRelay.Compose` and the comparison in `SettleSceneProof`.

`WorldCoverageRelay` holds the table a stream last sent and applies the
ordering rule for every kind of stream:

- `Before(now)`: the rows of the sent table that `now` no longer shows are
  taken away, as one record, ahead of any content;
- `After(now)`: `now` is sent whole, as one record, once the stream's image is
  complete;
- `Cut()`: the generation's table is forgotten.

The hub's fan-out, a session sink that leads a shared scene, and the
federation sink each hold one.

### One door on the hub

`Settle()` on `WorldOutputHub` brings every subscriber's image to the live world and
says whom it covers:

1. compose coverage and send `Before`;
2. deliver the pending document, rows or values;
3. deliver a snapshot when a step completed or step 2 delivered anything;
4. send `After`.

`DeliverDefinition`, `DeliverPresentation`, `DeliverState` and
`DeliverSnapshot` become private to it. A step's end, an administrative drain,
a restore, a history seek, a change to a world's observing sessions and an
attach each call `Settle` and nothing else. A document can then not reach a
reader without the snapshot that completes it, and an attach cannot prime from
a world newer than the fan-out's last record.

The federation sink follows the same shape inside its own delivery: `Before`
ahead of every record of the tick (where `RelaySessions` is called now), and
`After` once it wrote a snapshot or holds nothing accumulated.

## How each question in the brief is answered

1. **A stamp made from what the frame reads.** `Capture` returns inputs and
   provenance together. The floor dates the oldest content the frame can read,
   the previous pose endpoint included.
2. **Proof and state as one publication.** Coverage is a record the reader
   applies; the mark carries it with `Head`. The socket publishes nothing of
   its own.
3. **Attach.** `Settle` runs before the primer, so the primer and the stamp
   describe the same world. The new session is first shown by the `After`
   record of a settle, which every reader of the fan-out applies after the
   content it is true of.
4. **Liveness.** A new run needs no image. Its opening record is itself a
   record, so a paused world's readers move `Head` to it, and a frame captured
   after that has a floor at or above it once no history is read. A restore
   and a session change call `Settle`, which owes nothing to drain order.
5. **Stream identity.** The provenance names its publisher; the claim names
   its publisher. The door compares them itself.
6. **B8 and B9.** The sent-input ring binds to the delivery span at its one
   writer. `WorldSceneProof` is deleted.

## The findings, one by one

The citations were read on this branch.

**B1. A copied relay proof authorizes a newer image after withdrawal.**
Confirmed. The socket writes the table to its own field
(`WorldRemoteAuthority.cs:1139`) and the snapshot to the sink a few lines
earlier, the collect copies an open proof (`WorldPresentationCopy.cs:175`,
`Proof: proof`), and the door later captures the residency against the live
mirror (`WorldScreenBinder.Availability.cs:274`). Cannot recur: the table is
applied by the mirror and read from its mark at the door, nothing is copied,
and a run a withholding record broke is not in the mark.

**B2. The latest applied record does not date every input.** Confirmed.
`DeliverDefinition` applies the document and publishes the record's ordinal
(`WorldSessionMirror.cs:1117`), the body table is untouched, and a blended pose
reads the previous endpoint (`WorldSessionMirror.cs:996`). The stamper then
dates the frame from that head (`WorldFrameStamper.cs:89`). Cannot recur: the
floor is `Snapshot - 1` while a previous endpoint can be read. The second half,
a proof settled after a delivery that left values to a later snapshot
(`WorldSessionSink.cs:651`, `:665`), cannot recur because no sink settles
anything: a session is added only by `After`, which follows the snapshot.

**B3. Attach puts the previous stamp on newer state.** Confirmed.
`AttachSink` takes `OwnStamp` and then reads the live definition and builds a
primer (`WorldDocument.Delivery.cs:95`, `:97`, `:100`); a drain delivers
pending changes only after its batch (`WorldTick.Step.cs:100`). Cannot recur:
attach calls `Settle` first, and the session it admits is covered from a later
record of the fan-out, never from one already sent.

**B4. The sampler refuses a same-tick snapshot.** Confirmed.
`WorldProjectionSampler.TryProject` throws on `snapshot.Tick <=
m_lastObservedTick` (`WorldProjectionSampler.cs:174`) before it reads `due`,
and a paused drain emits at the tick the world stands at
(`WorldTick.Step.cs:890`). Two changes. A snapshot at the tick last observed is
an image the world made without stepping; it is accumulated and is always due,
since no later tick will carry it. The sampler, the snapshot history, the own
bodies and the sent table become one per-generation value the cut door
(`WorldFederationProjectionSink.TakeCut`, `:264`) replaces, so a restore cannot
leave one of them behind. No run forces an image, so `m_sessionImageOwed`
(`:566`, `:599`) is deleted.

**B5. A relayed window stays paused when its session is admitted while idle.**
Confirmed. `SettleIdle` drains before it settles sessions
(`WorldInstanceHost.Waves.cs:268`), and `PublishScreenSessions` only assigns
`ObservingSites` (`WorldInstanceHost.ScreenSessions.cs:295`). Cannot recur:
assigning a world's observing sessions is a hub operation that ends in
`Settle`, whose `After` sends the table as a record. The order of the drain and
the session settle no longer matters.

**B6. A paused restore leaves the boot client waiting.** Confirmed. The restore
marks the definition pending and delivers it alone
(`WorldPersistence.Checkpoint.cs:729`), and `WorldClient.Applied` publishes a
revision only for the span its last snapshot moved to (`WorldClient.cs:1430`).
Cannot recur: the restore calls `Settle`, which follows the definition with a
snapshot, and the hub has no other way to send one without the other.
`WorldTick.PresentRestoredTimeline`, which already pairs them by hand, becomes
the same call.

**B7. `Within` trusts its caller for stream identity.** Confirmed. For a frame
of another spanned stream `span` is true and `record` is zero
(`WorldSceneShare.cs:216`, `:218`), and the binder makes up for it with `Names`
(`WorldScreenBinder.Availability.cs:297`). Cannot recur: `WorldSceneShare` is
deleted, and `claim.Covers` compares publishers itself. `Issue` taking stamps
from its caller (`WorldSessionRelay.cs:32`) goes with it: the reader numbers
runs from records it applied.

**B8. Input history survives the prediction reset.** Confirmed. `Bind` resets
the seat on a span move (`Puck.World/WorldSeatPrediction.cs:263`) and the clock
at `:287`, while the ring clears only on endpoint or incarnation
(`Puck.World.Client/WorldSeatPrediction.cs:119`) and `TryFindSent` matches
without a span (`:155`). The ring keeps the endpoint mirror's `DeliverySpan`
beside the endpoint and incarnation. `Record`, its one writer, clears the ring
and the clock when any of the three moved, and `TryFindSent` finds nothing once
the span it holds is not the mirror's.

**B9. `WorldSceneProof.Close` and a forwarding wrapper.** Confirmed
(`WorldSceneProof.cs:34`, `WorldSessionSink.cs:353`). Both are deleted, the
first with its type and the second by calling the cursor.

## Where the guarantee stops

- **One frame.** The door reads the mark once a frame. A record that takes a
  session away is honoured from the next frame latched after the reader
  applied it.
- **The composer's honesty.** That `Compose` names everything a scene reads is
  review's, as the image-class row of
  [the hazards table](../../development/hazards.md#silent-invariants) already
  says of `WorldImageClasses.Judge`.
- **What reaches `Settle`.** The design assumes every change to what a session
  may read marks a delivery pending or changes the observing sessions. It was
  not checked for every input (open question 3).
- **Reads outside the capture.** A camera that follows a body, a seat's
  presented pose, audio and queued cues read the mirror directly. A cue queued
  before a run opened can still play after it (open question 5).
- **Program confirmation.** Raising an old program's floor rests on the
  composing revision moving with every input a program reads.
- **Retained render state.** Temporal history and lighting accumulated from
  frames drawn before a run opened are the chokepoint's steps 5 and 6.
- **Another authority's word.** A relayed table is that authority's statement
  about its own sessions and its own content.

## Cost

| Where | Work | Allocation | Locks |
|---|---|---|---|
| Reader, per record | One struct published | None | The publish buffer's writer lock, uncontended |
| Reader, per coverage record | One pass over the rows to carry run ordinals | One table | None new |
| Frame, per capture | One mark read; the document, state and body captures made today | None while no run opened past the held floor | None |
| Frame door, per judged frame | One mark read, one row lookup | None | None |
| Authority, per settle | One compose over the world's sessions, one compare with the table sent | A table only when it changed | None beyond the authority gate |
| Wire | A coverage record only when a row changed | | |

`SettleSceneProof` runs once per session sink per delivery today, and the
federation sink composes its table every tick, so the authority's work does not
grow. The restore path gains one snapshot.

## Implementation steps

Each step builds, and its check is a search or a build, not a run.

1. **The mark.** Add `WorldImageMark` and `WorldImageMarks`; publish from the
   mirror and the client. Delete both `m_revision` fields and `Applied`
   methods. *Check:* no `m_revision` in `WorldSessionMirror.cs` or
   `WorldClient.cs`; both projects build.
2. **The capture.** Add `Capture` and `WorldImageRead`; move
   `WorldRoutedScene.Follow` and the presenter's follow onto it; read blended
   poses from the read. Delete `WorldFrameDelivery` and the stamper's tick and
   lag logic. *Check:* `PresentedPosition` and `InterpolationAlpha` are no
   longer public on the mirror, and `Puck.World.Client` builds; no
   `WorldFrameDelivery` in `src/`.
3. **Coverage as a record.** Add `DeliverCoverage` to `IClientSink`; route
   `WorldFederationResponse.Sessions` to the sink. Delete
   `WorldRemoteAuthority.m_sessions`, `Sessions`, `RemoteSessions` and
   `WorldRelayedSessionTable`. *Check:* none of those names in `src/`.
4. **The authority.** Add `WorldImageCoverage` and its `Compose`, `WorldCoverageRelay`
   and `Settle` on the hub; make the hub's four delivery methods private.
   Delete `SettleSceneProof`, `CloseSceneProof`, `WorldSceneProof`,
   `WorldRelayedSession.Since`, `ShownSince`, the contiguity test and
   `m_sessionImageOwed`. *Check:* the four delivery methods have no caller outside
   `WorldOutputHub.cs`; `DeliverPending` has one caller.
5. **The door.** Add `WorldCoverageClaim`; `FramesShared` calls
   `claim.Covers`. Delete `WorldSceneShare`, `WorldProofStart`, `ShareOf`'s
   proof and the lead's second check. *Check:* no `WorldSceneShare` in `src/`.
6. **The sampler.** Same-tick snapshots are due; per-generation sink state is
   one value. *Check:* `TakeCut` assigns one field for that state.
7. **The seat.** Bind the sent ring to the delivery span. *Check:* `Record`
   reads `DeliverySpan`; `Bind` no longer resets the clock itself.
8. **Documents.** Replace "Every proof holds from a record" and the two
   paragraphs of [observation and display](../../architecture/worlds.md#observation-and-display)
   that describe proofs and relayed runs; add the hazards row. *Check:*
   `puck docs links`.

Steps 1 and 2 land together or the tree holds two stamps. Steps 3 to 5 are one
push for the same reason. Steps 6 and 7 are independent.

Steps 3 to 5 change a trust boundary, so they take an adversarial review by
another family.

## Verification requests

For the lead, each in the lab that owns session screens, headless, read with
`world.screens`:

1. Paused world, one edit: the window stays covered across the edit.
2. Paused world, a session screen added by an edit: the window is covered
   without a step.
3. Paused world, checkpoint restored: the window and the home view are covered
   without a step.
4. Remote viewer, a row withheld from the screen's session in the same
   generation: the window pauses on the frame after the record, and no frame
   drawn after it reads newer content.
5. A session attached during an administrative drain that also edits: no frame
   read before the edit is covered.
6. A sampled federation stream, paused world, one edit: the stream stays
   attached and the edit reaches the viewer.
7. `puck test --reproduce` on the benchmark world, since step 4 moves when a
   document is delivered within a tick.

## Open questions and their owners

1. **The fraction a paused boot client blends with.** If the host hands a
   fraction below one while its world is paused, the previous endpoint stays
   on screen and the floor stays below a new run. The mirror's own fraction
   reaches one after a step of wall time. Owner: the lead, by request 2 on the
   boot client. If it sticks, a coverage record sent by a settle that did not
   step tells the reader to drop its pose history.
2. **Document before simulation.** A step delivers pending changes before it
   builds its snapshot. Whether any subscriber needs them earlier in the tick
   was not read. Owner: the implementer of step 4.
3. **Every input to coverage reaches `Settle`.** A grant that stops a session
   observing must end in a settle. Owner: the implementer of step 4, checked by
   the review.
4. **`Settle` inside a drain.** The authority gate admits a nested operation
   between an install and the batch's delivery. Whether a snapshot may be
   built there was not read. Owner: the implementer of step 4.
5. **Cues across a run's opening.** Decided: part of steps 3 to 5, under
   the same rule as any frame. A cue is content a covered session reads, so
   a cue plays for that session only under a run that opened at or before
   the cue's record. `WorldCoverageClaim` enforces it, and the review of
   steps 3 to 5 checks it.
6. **Shared scenes among restricted sessions.** This is a duplicate internal
   mechanism, not a product capability, so the team decides it.
   `WorldImageClasses` already shares one mirror among the sessions of a
   disclosure class. The implementer of steps 3 to 5 counts the cases the
   scene-identity grouping reaches that `WorldImageClasses` does not:
   - if none remain, that push deletes the grouping;
   - if some do, the grouping stays as coverage on the lead's stream, and
     the push names the case.
7. **The mesh fence.** The stamper's remarks leave content an emitter keeps
   outside its program to it. Not read. Owner: the implementer of step 2.

## Systems considered

- `PublishBuffer<T>`: used for the mark. No new publication mechanism.
- `WorldImageClasses`: binds a follower's mirror to a leader's, in order,
  through the outbox. It decides which mirror a session presents; coverage
  decides which frames of it may be drawn. Kept.
- `DeliverySpan` and `DeliveryLatch`: say whether a span was open when a frame
  latched. They carry no ordinal, so they cannot date content inside a span.
  The seat's binding uses them.
- `WorldSessionMirror.CaptureBodyImage` and `FollowState`: the per-frame
  captures the read is built from.
- A fully immutable image per record was weighed and set aside: the state view
  is a mutable arena under a lock, and versioning it per record is a rewrite
  the floor makes unnecessary.
