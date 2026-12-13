# Authority, disclosure, and federation contracts

Use this checklist when changing ingress submission, grants, `WorldStateDisclosure`, cross-world transfers, or deterministic replay in `Puck.World.Server` / `Puck.World.Protocol`. See [`Puck.World.Server` README](../../../../src/Puck.World.Server/README.md).

## Submission, grants, and principals

- **Single ordered tick & envelope domain (`WorldServer.Step`, `WorldTick.EnqueueOrdered`):** Non-intent submissions enqueue onto one serialized authority domain (`SubmissionEnvelope`) under the authority/federation gate; loopback drains commands/grants/queries inline while definition swaps and mutations buffer to the tick boundary.
- **Channel ceilings & actor attribution:** Stamp `context.Principal` on ingress and validate subject legitimacy alongside `WorldGrants` (narrating refusals via `WorldOutputHub`). `ChannelReachMask.Meet(consent)` narrows reach for untrusted `Peer` contributors using `ChannelCeilings`, while trusted seats/consoles/addons follow their declared mask.
- **Operator-only admission & shared reauthorization:** Live `admission` policy changes run only via `world.admission` (`WorldSectionFacts.IsOperatorOnly`, `WorldGrants.TryAdmitMutation`). Both full installs (`CommitInstall`) and narrow edits (`TryInstallEdit`) share `PreparedAuthorityTransition.Reauthorize` to update connected peers/sessions (`WorldAdmissionDoor.AdmittingArrivalRow`).
- **Principal-scoped lifetimes (`WorldTick.ApplyServerEvent`):** `PeerDisconnected` and `SessionEnded` carry zero rows and revoke on apply; admissions only mint while `WorldPopulation.Stands` / pending session holds remain valid, making deferred cancellations safe against stale queued events. Locally simulated inhabitants hold zero rows (`Principal.World` rules act on them, using authored `inhabit` defaults rather than engine-seeded grants).

## Disclosure, stream spans, and replay

- **One disclosure door (`WorldStateDisclosure`, `WorldStateReadView`):** Never bypass filtered projections via command output, rule diagnostics, replay exports, or queries.
- **Atomic span transitions (`WorldDeliveryCursor`, `WorldStreamIngress`):** Every cut, generation bump, bind, or close moves `WorldStreamStamp` atomically—closing the old span and withdrawing the mirror before opening the next—and ends observing views via `WorldViewAccess.Available` / `WorldViewGraphHost.BindAccess` / `WorldServer.DetachSessionSinks`. Verify with `puck disclosure`.
- **Replay boundaries (`WorldReplayTape`, `WorldHistory`):** Replays reproduce the server event stream captured at the authority boundary (`world.history`, `help replay`). External/provider observations enter only through recorded doors so replays match without live side effects.

## Boundary handoff and control

- **Cross-world identity & `$origin` routing (`WorldFederationCodec`, `WorldTransferEscrow`):** Preserve transferred body identity without duplicating bodies on duplicate packets. `$origin` resolution (`WorldInstanceHost.TryResolveOrigin`) resolves `WorldMobilityIdentity.Origins` strictly through the current world's own `WorldAdmissionEntry.ReachedAt` pins (never dialing traveller-supplied endpoints; `body.place` reads `came=`). Route arrival verification solely through the lease door (`WorldTransferEscrow` `InstallLease` / `CommitLease`) rather than extending the legacy `Departed` table ([Transfers, federation and server](../../../../docs/plans/open-items.md#transfers-federation-and-server)).
- **Join, park, resume & control applications:** Reconnects re-bind session identity and generation and reapply grants (`world.parked`). `WorldEngagement` computes active control applications per principal (`help body.engage`), possession switches perception to the owning world, and screen pointers route via `WorldScreenRoute.Input`.
