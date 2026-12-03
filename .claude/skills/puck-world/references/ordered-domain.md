# The ordered submission domain

Every non-intent submission crosses the client/server boundary as ONE
`SubmissionEnvelope` into ONE FIFO — never split by kind. Files:
`src/Puck.World.Protocol/Protocol/SubmissionEnvelope.cs`,
`WorldSubmissionPayload.cs`, `WorldSubmissionResult.cs`,
`LoopbackTransport.cs`, `IServerLink.cs`, `IClientSink.cs`,
`IWorldServerHost.cs`; the drain lives in
`src/Puck.World.Server/WorldServer.cs` (`Submit`/`DrainOrdered`/`ApplyEnvelope`).

## Contents

- The envelope
- The payload union
- Completions, not return values
- Drain timing
- QUIC transport onto this same domain
- Echo routing
- The link
- Intents — the separate buffer
- Admission test
- Verifying

## The envelope

`SubmissionEnvelope` carries the ordered payload, the identity of the submitting
connection and principal, and the operation ID for a mutation.

- `SubmissionEnvelope.LocalConnectionId = 0` — the local stdin/loopback
  connection. `WorldPeerHost` assigns positive connection ids to admitted
  remote peers.
- `Sequence` advances for each submission on a connection. `CorrelationId`
  associates a completion with its submission. `LoopbackTransport.Mint`
  advances both counters.
- The transport stamps the acting `Principal`. `LoopbackTransport.Query`
  passes its caller's principal. `WorldPeerHost` stamps the peer it admitted.

## The payload union: exactly 13 kinds

`WorldSubmissionPayload` (private ctor, nested sealed records):
`Command(WorldCommand)`, `Grant(WorldGrant)`, `Revoke(WorldGrant)`,
`Session(SessionRequest)`, `Rebuild(WorldRebuildRequest)` (`world.reset`/
`world.load`/`world.reload` — one closed `WorldRebuildKind` union carrying an
optional document, a typed `WorldRebuildOrigin` (a `File` the console read
or a hosted world's `Store` the silo read, stated by the producer and never
inferred from a spelling), and a CAS `sha256-64` content-hash pin, see
[documents.md](documents.md); the replay tape covers the
trio, see [replay.md](replay.md)),
`Mutation(WorldMutation)` (mounting/unmounting/reloading/enabling/disabling
an addon rides this leaf too — `UpsertAddon`/`RemoveAddon`, see
[addons.md](addons.md); there is no separate addon-lifecycle leaf), `Undo(int Count)`,
`Composition(WorldComposition)`, `Lever(WorldSessionLever)`,
`Query(WorldQuery)`,
`ScreenOp(WorldScreenOp)` (`screen.insert`/`.eject`/`.select`/`.options`/
`.link`/`.unlink`, see [engagement.md](engagement.md)),
`Designation(WorldDesignation)` (a subject-bearing target-register write —
`Server.WorldServer.ApplyDesignation`; applies synchronously, same row as
`Command`/`Grant`/etc. below), and `Operation(WorldMachineOperation)` (a generic
ordered operation on one named machine instance; `WorldServer.ApplyMachineOperation`
checks `Control` on the machine subject, completes with a typed
`WorldSubmissionResult.MachineOperation`, and refuses while a recording is armed,
because the tape does not capture it).
`IntentSubmission` is deliberately NOT a payload —
intents ride their own buffer (below).

`WorldSubmissionKind` wire discriminants are fixed: `Command = 1`,
`Grant = 2`, `Revoke = 3`, `Session = 4`, `Rebuild = 5`, `Mutation = 6`,
`Undo = 7`, `Composition = 8`, `Lever = 9`, `Query = 10`,
`ScreenOp = 11`, `Designation = 12`, `Operation = 13`.

Each kind has exactly one canonical encoder/decoder pair in
`WorldSubmissionCodec.cs`. `WorldFrameCodec.cs` wraps a leaf as little-endian
`[u32 following-length][u8 kind][payload]`, enforces a hard cap selected by
kind before decode, and rejects malformed input with a `WorldCodecRefusal`
name. Loopback always performs frame encode then decode before constructing
the envelope, even when replay is not armed. `WorldProtocol.WireProtocolKey`
names the interactive dialect, checked by `WorldHelloDoor`; whether two builds can talk is decided beneath it, by
the peer handshake's `WorldWire.Identity`. Both are independent of replay
magic and guest ABI pins.

## Completions, not return values

No submission returns a value. `IWorldServerHost.Submit(envelope,
Action<WorldSubmissionResult>? completion)` — six result kinds:
`Ack` (`Ack.Instance`; says only "the envelope finished draining" — the
accept/reject outcome travels on stderr and through `WorldServer.EchoTap`),
`Session(SessionReply)`, `Query(QueryAnswer)`,
`MachineOperation(MachineOperationResult)`, `Mutation(WorldMutationOutcome)` and
`Refusal(Code, Detail)` (an ingress or transport refusal that forms no mutation outcome). On loopback the completion has
already fired before `Submit` returns when the submission applies inline on
the thread that collects the server's outbox; console verbs format their
result lines FROM the reply the callback receives, never from a live read after
the call. A loopback completion is the host loop's: `IWorldServerHost.Submit`
stores it routed through the server's `WorldOutputHub` outbox, so one a tick
raises (a buffered mutation's outcome) or another thread raises reaches the
client when the outbox collects, right after that tick and before its hooks.
`WorldServer.EchoTap` and `WorldServer.SaveEffectTap` are routed the same way
at their assignment. The public `WorldServer.Submit`, which socket peers and
forwarded travellers use, keeps its completion on the raising thread.
`Refusal(Code, Detail)` (an ingress or transport refusal that forms no mutation outcome).
Local queries and session requests receive their answer inside the boundary
window. Console verbs format their answer from the reply. Buffered edits
settle at the apply boundary.

## Drain timing

`WorldServer.Submit` enqueues then drains the whole queue inline on the tick
thread (reentrancy-guarded — a re-entrant submit re-enqueues into the outer
drain rather than recursing). Per-kind application:

| Kind | Applies |
|---|---|
| Command, Grant, Revoke, Session, Composition, Lever, Query, ScreenOp, Designation, Operation | synchronously at ordered-domain submit |
| Rebuild, Mutation, Undo | buffer (`WorldPendingOp.Rebuild`/`Mutate`/`Undo`) to the tick boundary; drained FIFO by `DrainPendingOps` at the top of `Step`, before intents |

Consequences for scripts: within one stdin batch, a grant submitted before a
command is visible to that command (grant-then-warp applies the warp against
the NEW table), and a mutation followed by an `Immediate` read is serialized
by the console's drain barrier (see [console.md](console.md)). The
`ApplyEnvelope` `default:` arm throws — a new payload kind without an arm is
a loud build-time authoring gap, never a silent drop.

`PeerAdmitted` and `PeerDisconnected` are server-authored lifecycle events,
not client payloads. They apply on the tick thread at their lifecycle point
and are recorded in the replay authority stream. They carry the affected
`(bodyIndex, generation, source, identity)` rows and the grants minted or
revoked at the point of effect. Application goes through the ordinary
population and grant doors; the replay tape observes the applied event in
drain order. A client can never submit one.

## QUIC transport onto this same domain

`src/Puck.World.Server/WorldPeerHost.cs` is a QUIC listener bound from
`host.listen`/`--listen` (a document field; a document with no `listen` never
opens a socket). Per connection: the raw Hello handshake
(`WorldHelloDoor.TryAccept`) runs off the tick thread — it touches no server
state — then admission (`WorldServer.TryAdmitPeerConnection` →
`TryAdmitVerifiedParticipant`, which takes the door's verdict and never raw
grant rows), every subsequent frame
decoded via `WorldFrameCodec`/`WorldSubmissionCodec`, and disconnect
(`WorldServer.DisconnectPeerConnection`) are marshaled onto the tick thread —
`WorldServer`/`WorldPopulation`/`WorldGrants` carry no lock, so nothing here
may touch them from a background thread directly. `WorldPeerHost.DrainPending`
runs at the top of every fixed step (`WorldServerStepShell.Step`, before
`WorldServer.Step`), applying everything a connection's background reader
queued since the last tick — the "deterministic fair merge" window is, for
v1, one global FIFO (no per-connection quotas or bounded-queue backpressure).
A submitted frame's payload is re-stamped with the connection's admitted
`Peer` principal via `with` before it becomes an envelope (Command/Session/
Mutation each carry their OWN embedded principal, read directly by their
handlers rather than the envelope's copy) — a handler reads the identity the
door resolved, never the one the client's bytes claimed.

v1 is strictly request-then-response per connection (no correlation id on the
wire); the downstream reply is a NEW small grammar
(`src/Puck.World.Protocol/Codecs/WorldPeerWireFormat.cs`) carrying exactly the Completion lane
(`WorldSubmissionResult`), not one of `WorldSubmissionCodec`'s thirteen leaves,
and not the streamed snapshot/definition/composition/lever lanes `WorldOutputHub`
scaffolds. `--connect <host:port>` does not speak this door as a client: it
enqueues a federation transfer (`WorldInstanceHost.EnqueueTransfer` with
`TransferDestination.Remote`) authenticated over `Puck.Networking.IAuthenticator`
(`WorldAttestedAuthenticator`, a signed claim over the challenge — never a
shared secret), a separate dialect from the Hello + leaf-codec grammar above.
`world.peers`
(`WorldNetworkCommandModule`) echoes the connection table.

## Echo routing

`WorldEditEcho(Message, Rejected, Kind, Mutation?, Denied, ConnectionId,
CorrelationId)` (top of `WorldServer.cs`; `WorldEditEchoKind`: `Mutation`,
`DocumentDefaults`, `GrantTable`). `ApplyEnvelope` stamps the envelope's
connection/correlation identity onto every apply method; the BUFFERED kinds
carry it inside their `WorldPendingOp`, because their echo fires later (from
`DrainPendingOps`) than their submission. The correlation IS consumed
locally: `IServerLink.SubmitEnvelope` returns the minted correlation id
(`0` = none — a codec refusal, a federated link), a buffered-mutation verb
registers it against its verb name in `WorldDeferredVerbEchoes` (the
registering `Submit(link, mutation, echoes, verb)` overload), and the
`EchoTap` subscriber (`WorldPostBuildWiring`) takes the entry back when the
verdict fires — a LOCAL submission's verdict prints an accountable
`[<verb>: …]` line, on stderr beside the verb-agnostic narration for a
rejection and on stdout for an acceptance.

A scoped replay submits its timed inputs and recorded tape under
`SubmissionEnvelope.ScopedReplayConnectionId`, so the `EchoTap` subscriber
tells them from the seat's own submissions (which share the principal): an
applied one is neither narrated on stderr nor sent to a toast, console row
or cue (`replay.scope` reads its progress), while a refusal still is. The toast
half of that rule is `WorldToastPolicy`, which also withholds the toast from every
`Console`-stamped (operator) echo, applied or refused
([HUD](hud.md#verbs)).

## The link

- `IServerLink`: the client-facing surface — `SubmitIntent`, `SubmitEnvelope`
  (the one member an implementation writes for every fire-and-forget
  payload), `SubmitSession`, and `Query`. Each per-kind `Submit*` is a
  `ServerLinkSubmissions` extension method over `SubmitEnvelope`, so it
  resolves through a variable of the concrete link type too.
- `IWorldServerHost` exposes `AttachSink`, `EnqueueIntent`, `Submit`, and
  `RequireInlineSubmission`. The last uses `WorldServer.ThrowIfTickPending`
  to refuse an inline answer from an authority with an incomplete tick.
- `HostLoop` registers the pump before its first input capture.
  `FixedStepPump` opens `WorldLinkBoundary` for control and step work.
  Outside that window, `LoopbackTransport` queues fire-and-forget work before
  `Mint` and refuses `Query` and `SubmitSession`. The next settled boundary
  drains the queue in order. The roster resolves a controller's preference
  from `WorldRosterProfiles`, which `WorldHostStep` publishes after collect.
- `IClientSink` — 7 deliveries: `DeliverSnapshot`, `DeliverAnswer`,
  `DeliverDefinition` (a shape change), `DeliverState` (a value-only write),
  both carrying the definition's `WorldDocumentVersion` (activation plus install
  ordinal, also on every `WorldMutationOutcome`; a mutation payload composed on a
  read carries that activation as `ExpectedActivation`, refused on mismatch as
  `world.mutation.activation-mismatch`), `DeliverCut` (a stream's cut or end,
  with no content), `DeliverComposition`, `DeliverSessionLever`. Snapshot,
  definition and state deliveries carry the `WorldStreamStamp` their stream's
  cursor issued; the authority's own fan-out passes `WorldStreamStamp.Unspanned`
  ([the Protocol README](../../../../src/Puck.World.Protocol/README.md)).
- `AttachSink` is a subscribe (multi-sink via `WorldOutputHub`, with a primer
  snapshot to the newly attached sink only).
- Every payload kind is reachable from the local loopback, an admitted socket
  peer (`WorldPeerHost`) and a federation forwarder
  (`WorldLocalForwardedAuthority.TryApplySubmission`), so the replay taps live
  on `WorldServer`, never on a transport. `WorldServer.SubmissionTap` fires in
  `ApplyEnvelope` after the stale-session refusal and before the kind applies,
  so a grant the door refuses is still taped and the refusal reproduces
  identically on replay (see [replay.md](replay.md)); the tape records commands,
  grants, revokes, sessions, designations, undos, compositions and queries from
  it. `LoopbackTransport.IntentTap` taps only the local intent stream; intents
  from elsewhere arrive as federated images (`FederatedIntentTap`). A mutation
  is taped by `MutationTap`, plus `MutationOutcomeTap` for the accept/refuse
  verdict. `WorldServer.ServerEventTap` separately records the
  two server-event cases after their point of effect. `WorldServer.RebuildTap`
  and `ScreenOpTap` capture rebuilds and screen operations at their server apply
  points instead of at submission, because their CAS pin is not knowable any
  earlier. Every ordered-domain payload kind is therefore covered except `Lever`
  (the boot instance's schedule lever rides the `RateLever` entry) and `Operation`
  (refused while recording).

## Intents — the separate buffer

`PlayerIntent` (`src/Puck.World.Schema/PlayerIntent.cs`) carries 32 inline
64-bit numeric lanes and 64 held buttons packed into one `ulong`. Normalized
levels are Q48.16; Relative displacements are Q32.32 in the same numeric bank. The
compiled `WorldChannelTable` assigns declaration-order slots independently
within each bank: addresses 0–31 are numeric and 32–95 are buttons. Names and
motion roles resolve through that table, never through a declaration index.
No role owns a fixed slot. `ChannelShape` is `Bipolar`, `Unipolar`, `Binary`, or `Relative`;
binary values quantize at ingress and edges derive against the previous
sub-step. Reach and consent have independent numeric/button bit banks; target
register reach has its own 64-bit bank.

`IntentSubmission(Tick, EntityIndex, Intent, Principal, HeldChannels)`
enqueues through `IWorldServerHost.EnqueueIntent` into the server's own
queue (`m_intents`), drained inside `Step` — no envelope, no completion,
because the fold is arrival-order-independent: unipolar/binary channels max
across contributors, bipolar channels sum raw and unclamped with the single
clamp deferred to `FoldChannelContributions` (a per-contributor clamp would
make the result order-dependent). `HeldChannels` is the always-overlay
device image of the composition (non-role) channels; movement roles ride
`Intent`.

Per-entity intent sources: `IntentSource` = `Live`, `Idle`, `Producer(name)`
(a named producer program, whose `ProduceSteeringIntent` op dispatches between
its roam and approach runtime shapes on whether this tick's sense found a
target; a producer reading a register — `designated`, `navigated` — holds the
body still while the register is empty or cleared unless its target source
states `fallback: Roam`); the per-tick merge rule is tape > submitted > producer > zero, with
`body.press` always overlaying.

## Admission test

A new game genre must be expressible as different DATA through these
existing messages. If a feature seems to need a genre-specific message kind,
the surface is wrong: generalize it or move the specificity into a document
row.

## Verifying

No committed battery covers the ordered-domain envelope. Verify the ordering
contract by RUNNING THE APP: one stdin batch interleaving a grant and the
command that needs it, plus the reversed order as the discriminating
control.
