# Authority and tick contracts

Read [joining, authority and admission](../../../../docs/architecture/worlds.md#joining-authority-and-admission) for the model. Use this map when changing an ingress, the tick fold or the boundary between worlds.

## Submission and admission

- An ingress stamps the authenticated acting principal. Read `context.Principal` in a handler. `WorldGrants` returns a verdict. Check subject legitimacy as well as the grant. An untrusted peer needs a grant to its own concrete subject. Leave an attributable refusal in the existing output path. Server narration passes through `WorldOutputHub`.
- Channel authority: `ChannelReachMask.Meet(consent)` narrows reach only for an untrusted contributor (`Peer`). Ceilings are per ordinal (`ChannelCeilings`), read from the occupying seat's own row, and are never consulted for a trusted contributor. A trusted contributor (a console, a seat, a document-mounted addon) is bound by its own declared mask. An untrusted delta with no authored consent is refused at staging and never reaches the fold.
- Local and remote simulation submissions both reach the ordered `SubmissionEnvelope` domain. Use the completion for the verdict, and read back the resulting state. Commands submitted during a drain must respect its publication boundary. Dry runs, console queries and presentation actions follow the routing of their command module.
- Apply edits through `TryApplyMutation` and the tick journal. A document change prepares and validates the whole resulting definition before swapping any of it into use. An authored rule's effect lowers to the existing mutation vocabulary.

## Disclosure and retention

Use `WorldStateDisclosure` in Schema, the authority's `WorldStateReadView` and the Protocol mirror to trace a read. Avoid introducing a second unfiltered read through command output, rule diagnostics, a replay export or a participant query. For delivery, distinguish the principal's permitted projection from the state the authority uses to step. `WorldDeliveryCursor` decides cuts and issues `WorldStreamStamp` values, `IClientSink.DeliverCut` and `IClientSink.CloseSpan` withdraw a mirror to the undisclosed document when access shrinks or a session ends, and `WorldStreamIngress` orders a mirror's records per span.

`WorldStreamIngress` moves its span on every cut, generation step, first bind and close in one step under its gate: it ends the old span, runs the mirror's withdrawal, and only then opens the next, so no frame pairs pre-cut content with the post-cut span. It takes unspanned records (`WorldStreamStamp.Unspanned`) only before it was ever bound, and no stream that closed on it binds it again. A view any of whose spans has ended is unavailable (`WorldViewAccess.Available`), so its node pauses rather than rendering pictures no reader may be given. `WorldViewGraphHost.BindAccess` hands each view its route (`IRenderGraphInstances.SetRoute`) beside `IRenderGraphInstances.Withdraw`, which drops a view's outputs when its epoch moves. A world that stops ends every session observing it: each stream sends its terminal record (`WorldServer.DetachSessionSinks`).

A replay reproduces the stream captured at its boundary. Check what the tape records before using a matching hash to claim an external or presentation effect. Trace capture, restore and verification through `WorldReplayTape` and `WorldHistory`. Inspect with live `help replay` and `help world.history`. [Transfer and replay](../../../../docs/architecture/worlds.md#transfer-determinism-and-replay)

## Boundary handoff and control

- Follow the adjacency and federation code in Server and the wire records in Protocol. Preserve the transferred body's identity and treat escrow and authority acceptance as separate from observation of the destination. A repeated packet must never produce a second live body. [Adjacency and crossing](../../../../docs/architecture/worlds.md#adjacency-and-crossing)
- A traveller's way back (`WorldMobilityIdentity.Origins`) rides its identity and changes only where a destination lands it (`WorldTravelOrigins.Arrive` in the escrow's `Land`), never at the source, whose detach compares the reserved identity. A `$origin` door resolves it in `WorldInstanceHost.TryResolveOrigin`; `body.place` reads it as `came=`. [Server README](../../../../src/Puck.World.Server/README.md)
- Follow join, park, resume and expiry through the session owner. Bind the reconnect to the current session identity and generation before restoring control. Reapply rights through the grant path. Inspect parked bodies with `world.parked`.
- `WorldEngagement` derives the control application set for a principal. Possession also changes which world supplies perception. For terminals and tabletops, trace target and kit selection through the authored route, and frame the view on the presentation side. Route screen pointer hits through `WorldScreenRoute.Input`. Inspect the active application with `help body.engage`.
