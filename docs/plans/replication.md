# Replication and the wire

One generated wire definition (`WireRecordGenerator`, `[WireRecord]`, `WorldOwnBodyStream`, `WorldOwnBodyReceiver`) for codecs, exact quantized deltas, digests, and interest-budgeted streams.

## The decisions

Decisions 2 to 9 are the design the open steps build.

### Decision 2: the wire form of a value

- **Byte-aligned values, bit-packed masks and booleans.** A record of
  fixed-width members copies as one block, the digest needs no bit cursor, and
  a later compressor sees clean input. A bit-level writer is a measured later
  step, taken only if the trace shows sub-byte waste is a large share of what
  remains.
- **Fixed-point values travel as exact differences**, taken in wrapping 64-bit
  arithmetic, mapped to unsigned so small magnitudes of either sign are small,
  and written at a variable width; wrapping subtraction and addition are
  inverses for every pair, so reconstruction is exact. A member with a
  declared range is checked after reconstruction and refused outside it.
- **One exact form for every recipient, to begin with.** A shifted form for
  presentation recipients saves about a byte an axis at the price of a second
  form; an exact predictor (decision 5) removes more. The precision a tier
  receives stays an authored surface, taken up only if the trace shows the low
  bits are what is left to save.
- **A lossy form is allowed only on a member no simulator reads**, declared
  with its error (smallest-three, for example). It is never applied to
  `FixedQuaternion` state a step reads, since rebuilding a component from the
  unit norm does not reproduce the stored bits.

Exactness is what lets a recipient's reconstructed state be hashed against the
authority's. Still to find out: the width classes, from the trace.

### Decision 3: the transport lane

Decided, with its reasons, in
[the register](../decisions/worlds-and-federation.md#the-wires-transport-lane):
reliable ordered streams, no design that depends on unreliable delivery, a
record form independent of the lane, and no second QUIC binding without a
measurement. What remains open here: Puck has one stream per connection today
(`QuicPeerTransport.MaxInboundStreams`), shared by an observation's documents
and samples, so splitting streams by class, a datagram lane, or .NET's
datagrams wait for the stall instrument, how old a sample is when applied under
injected loss and delay on the debug world's remote seat (step 11). Row deltas
(decision 9) and predicted or extrapolated bodies (decisions 5 and 7) shrink
the problem first, and one slow view among several through portals is a budget
question (decision 6) before a transport one.

### Decision 4: what a delta is a difference against

**Favoured: a held image per stream.** For each body, the stream keeps the last
sample its recipient is known to hold. A send compares each chosen body's
current sample with the held one, writes a mask of the members that differ and
their exact differences, and replaces the held sample.

- **On a reliable stream, written means held.** The held image advances in the
  call that queues the record; no acknowledgement, no ring and no lag cliff
  remain. A sample the queue cannot take is not sent and not counted as held.
  Only a record that cannot be skipped (a document, an event) ends the stream
  when it cannot be queued.
- **On an unreliable lane, acknowledged means held**: the record names the tick
  of the sample it is a difference against.
- **A budget fits**: an omitted body's held sample stays, so a recipient's
  image is always whole.
- **Sharing survives the budget**: encodings are keyed by the pair of samples
  (held, current) for one body, shared by every recipient who held the same
  earlier sample.
- **Verified, not assumed.** Each record carries a short digest folded from the
  samples it changed, computed once per sample at the authority. A mismatch
  proves a decode, baseline or disclosure defect at the first record it
  touches, names the body, and the recipient asks for a fresh primer. It is not
  a defence against cheating.

**Invariant.** A stream's held image equals what its recipient holds after
applying every record written to it. **Enforced by** one door: the stream's
writer is the only code that advances the held image, in the call that queues
the record; the digest checks it at the recipient. **Where it stops:** at any
hop that forwards a stream; a relay forwards every record in order or cuts the
stream, which step 3 confirms for `WorldTravelerProjection` before it removes
the acknowledgement. A dirty-mask design set by writes is rejected: a bit set
by a write the recipient cannot see would shape what it is sent
([disclosure's delta decision](../decisions/state-and-language.md#a-delta-is-a-difference-of-views-owned-by-the-stream)).

### Decision 5: what a sample holds

**Favoured: the section is the unit of replication.**

- **Pose comes from the pose section**, exact (`BodyPoseSection`), not from a
  float copy; members that are floats by nature (colour) declare a quantized
  form.
- **Each tier sees a set of sections.** An observer sees pose and appearance;
  the body's own seat sees the sections its step reads (decision 7); a replica
  what its tier discloses; a neighbouring authority the exact pose it needs for
  contact. One record family serves the checkpoint, every recipient and the
  neighbour.
- **Identity is sent once**: members that change only at spawn share one mask
  bit, and strings a stream repeats become small numbers its primer defines.
- **State and events are separate records.** A pose is superseded by the next;
  a teleport, a carry, a cue or an input answer must arrive once and in order,
  so only state is ever skipped under pressure.
- **The section's digest is the fragment hash**, so the wire's verification and
  the checkpoint's fold are one mechanism.

**Bodies as anchors (a measured step, step 8).** As `StateCellClock` already
sends a value, a rate and a tick, a body's sample can carry its exact velocity,
both ends run the same integer extrapolation from the held sample, and the wire
carries only the difference, which is zero or a few raw units for steady motion
and hides a short stall. By this plan's arithmetic (not a measurement) an exact
first-order sample of a body running straight is about 9 bytes and about 18
while it turns, against 102 today; at 14 bytes, 200 moving bodies at 30 samples
a second are about 0.67 megabits a second for one recipient.

### Decision 6: interest and priority under a byte budget

1. **Disclosure first, and it stays the engine's.** `WorldRecipientView` decides
   what may be sent; an anchor for a recipient with no body, and separate radii
   for entering and leaving, land here.
2. **Priority is an authored program over disclosed inputs.** An
   `ExpressionProgram` reads a fixed set of inputs built only from the
   recipient's view (distance, speed, time since this recipient was sent the
   body, whether it designated it) and returns a weight; the neutral default
   lives in the standard package. The engine clamps the weight to a positive
   floor, accumulates (reset when sent, carried when skipped), fills and
   accounts.
3. **The budget is a byte count, and the generator's sizer makes it exact.**
   Scope changes, events and the seat's own continuation are served from a
   reserved share first.
4. **Cadence is tied to the body, not the recipient**, so every recipient who
   sees a body at one tier is sent it on the same ticks and the per-body
   encoding is shared; the accumulator decides only what a tight budget defers.
5. **The recipient may ask for less**: each stream's budget is the smaller of
   the authority's authored cap and what the recipient asked for, so a client
   divides its own downstream among its views.

**Invariant.** Every byte, count, mask and send decision of a stream is a
function of its recipient's view and its own held image. **Enforced by** the
priority program's input type, built only from `WorldRecipientView`, and masks
from decision 4's comparison; the disclosure harness checks it with two worlds
that differ only in hidden state. **Where it stops:** at wall-clock and
machine-resource channels. The program runs at send cadence over the bodies
the filter admits; how the rule engine evaluates one program over many rows is
the first thing step 5 reads, and scoring by cell beyond a distance is the
fallback.

### Decision 7: the seat's own body

**Favoured: digest-first continuation inside the read-set limit.**

- The continuation is the set of body sections the step reads, taken from the
  one list that orders them (`WorldPopulationEntryCheckpoint.Walk`), less the
  sections that hold other principals or authority-only state.
- Every input answer carries the slot digest of those sections at the answered
  tick; a match costs eight bytes and no rollback. On a mismatch the client
  sends its per-section digests and the authority returns only the sections
  that differ, as exact differences, which names the diverged section.
- Prediction is admitted only for a body whose step reads nothing the seat
  lacks; the first proving case is locomotion against static contact.

Two preconditions: the step must be reachable from the client (one step,
never a client copy), and the read set beyond the sections (the contact field,
solid scales, registers, the motion program) must be pinned or sent.
**Invariant.** Equal step code, sections and applied inputs through a tick give
equal section digests at that tick. **Enforced by** the continuation being the
sections the visitor walks; a sync test (restore, step, compare) finds a read
the sections miss. **Where it stops:** at state the step reads from outside the
body, where prediction is refused rather than approximated. Nothing is
predicted across a portal's cut. This feeds the combat netcode design that
[play's readable interaction](play.md#readable-interaction) owns.

### Decision 8: compression

**Favoured: last, measured, and stateless per frame.** Frames above a size
threshold are compressed each alone, against a shared read-only dictionary
where one pays. A dictionary is trained per world from recorded,
already-disclosed traffic, named by its content pin and announced at the
portal; a recipient without it is sent uncompressed frames (a derived product,
so a miss is never a refusal). The declared uncompressed length is checked
against the frame kind's cap before anything is allocated. Never put a secret
and attacker-influenced text in one compression context whose output length
the attacker can see. A persistent stream compressor stays the comparison the
measurement runs against (zlib's default state is about 256 KB a stream, about
2.5 GB at ten thousand connections).

### Decision 9: documents and checkpoints as records

- **A shape change travels as the rows that changed**, as generated records,
  never as the whole definition.
- **A checkpoint is a manifest that names content-addressed chunks.** Each
  unchanged population segment or body section is a chunk already stored; a
  capture writes the chunks that changed, verifies them, and publishes one
  complete manifest in a single atomic step, so no restore sees part of an
  image. Restore checks every chunk the manifest names and refuses a partial
  image by name. Rows are staggered across steps and encoded off the step
  thread; compression sits outside a chunk's identity; authority chunks never
  enter the pool observers fetch from. A chain of deltas from a full image is
  rejected: one lost link loses the rest.
- **Upstream intents carry a mask** of the lanes that moved.

### The replication bar

The owner delegated the one question to the lead, who decided it: replication
gets a bar, set from step 3's measurement and not before it, read by the crowd
of bot peers. Until step 3 has run, the steps use 200 visible moving bodies as
the crowd and report megabits a second for one recipient, a working figure and
nobody's ruling. The budget each world gives its recipients is an authored
value either way.

## The build order

2. **The checkpoint's round trip (`wire-checkpoint`).** Every section of `WorldAuthorityCheckpointCodec` is a generated record or shape, and only the envelope is written by hand. *Check still to run:* a checkpoint taken and restored on a gallery root gives the same state hash.
3. **Exact samples against a held image (`body-samples`).** Replace `WriteEntity`, `ReadEntity`, `WorldBodyImage.Encode`, `WorldBodyHistory` and `WorldSnapshotReceiver` with a generated exact sample record, one held image per reliable stream (no 8-sample ring or per-snapshot ack), derived change masks, record digest checks, split state vs event records, numbered repeated strings, and generated field-cell observations (reusing `WorldOwnBodyStream`). *Check:* `world.tick.interest-bytes` / `world.tick.interest-bodies` falls `>= 5x` on a 200-body crowd; delayed/stalled readers reconstruct exact digests; disclosure harness stays green.
4. **Rows as records (`row-records`).** Replaced creations, shade programs, placement rows and holdings already travel as rows (`WorldPresentationRows`, `IClientSink.DeliverPresentation`); every other shape change still sends the whole document to every sink (`WorldDocument.DeliverPending`, `WorldOutputHub.DeliverDefinition`; each `WorldDeliveryCursor` walks every row and serializes and hashes per sink), so a change costs sessions times document size. Deliver shape changes as row records rather than whole compact JSON definitions, refining the manifest ([a hosted world on a client](remote-content.md)'s decision 4) from root members down to rows; serialize once per audience; send audio as content pins. *Check:* on the debug-world pair the first document delivery's bytes, counted per stream, are the manifest's size when both processes boot one package; a one-row edit (`world.row.set`) delivers bytes in proportion to the row per sink; no record exceeds one row.
5. **Interest under a budget (`interest-budget`).** Today `WorldInterestFrame.Project` is a grid query and a distance test with no priority, and [disclosure](disclosure.md)'s body interest item (I1) waits on this step for its anchor, hysteresis and accumulator. Add authority-granted anchor, hysteresis radii, authored priority program in `worlds/standard/`, priority accumulator, body-tied cadence and per-stream byte budget (`WorldInterestFrame`). *Check:* boundary-oscillating body stays stable; unembodied spectator with anchor receives bodies; age stays bounded; hidden-state variants yield identical bytes and send ticks; seat answers keep reserved share beside portal views.
6. **The seat's continuation (`seat-continuation`).** Short design first (step placement, read set, prediction admission), then digest-first `WorldInputAnswer` (8-byte digest when matching, sections on mismatch) and client replay. *Check:* undisturbed remote seat matches authority section digests with zero rollbacks; late input or push causes one converging rollback; no other recipient receives the continuation.
7. **The links (`wire-links`, code size step 4).** Convert remaining hand-written submission, federation control, replay and peer codecs, JSON unions (`WorldSubmissionCodec`), tape leaves, and masked 32-lane intents (`WorldGrantWire` and `WireWriter.BeginBlock` are already in). *Check:* zero hand-written wire codecs outside external-format escapes.
8. **Bodies as anchors (`body-anchors`, conditional).** Build only if step 3's histogram shows near-zero second-order residuals for steady motion.
9. **Checkpoint chunks (`checkpoint-chunks`).** A cadence checkpoint stalls every row of a silo at once (`WorldSiloHost.CaptureRowsArmedByCadence`; capture and encode under the gate in `WorldSiloHost.TryQueueCheckpoint`, `TryCaptureRow` and `WorldAuthorityCheckpointCodec.Encode`). Stagger rows, encode off the step thread from a copy-on-write image, and replace monolithic step-thread checkpoint writes with a manifest of content-addressed chunks (`ContentAddressedStore`) written off the step thread. *Check:* idle silo cadence writes a fraction of full size; interrupted publish restores prior manifest with exact state hash.
10. **Compression, measured (`wire-compression`).** Benchmark raw vs per-frame zstd vs trained-dictionary zstd vs persistent stream on held-out post-delta sessions by size bucket; enable only where held-out bytes fall after headers.
11. **Transport lanes (`stream-lanes`, conditional).** Add stall instrumentation with step 3; split stream classes or pursue msquic datagrams only if injected-loss measurements (1–3% loss at 50–300 ms) show material sample-age stalls.

## Key measurements & open decisions

- **Step 3 sets the replication bar:** measure bytes/moving-body/sample, Mbps at 200 visible moving bodies, register share, per-member change frequency, first/second-order delta histograms, attitude-from-heading frequency, and ack-lag full-table cliff before setting the working bar.
- **Step 5/6/9/10/11 counts:** cross-recipient encoding reuse, priority work at 1,000 recipients × 200 candidates, digest match/rollback rate, chunk write bytes, held-out compression buckets, and sample age under loss.
- **Lead check:** confirm computing a wire format identity at handshake from `[WireRecord]` definitions (never recorded, no gate) fits the no-recorded-fingerprints ruling.

---

[Plans](README.md) · [Code size](code-size.md) · [Disclosure](disclosure.md) · [Open items](open-items.md#transfers-federation-and-server) · [Decisions](../decisions/worlds-and-federation.md#the-wires-transport-lane)
