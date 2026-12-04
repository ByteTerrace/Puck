# Companion custody protocol

Per-authority crossing-log state machine (`WorldCrossingRecord.cs`) checked by the executable small-scope model (`tests/Puck.World.Protocol.Tests/CompanionCustodyModel.cs`, `CompanionCustodyModelLawTests.cs`) and refinement suite (`CompanionCustodyRefinementLawTests`). Every protocol change is expressed in the model first before updating engine code. Settled rulings live in [companions decisions](../decisions/companions.md) and [lease-missed recall](../decisions/worlds-and-federation.md#recall-after-a-missed-lease).

Steps 1–5 (titled incarnations, durable hop authorization/verification/commit/settlement, held slot reservation, basic crossing refinement) are built; durable record kinds for later steps already exist in `WorldCrossingRecord.cs`.

## Build plan (remaining steps 6–10)

6. **Separation, stranding, shed and retire.** Implement the drain separation sweep, `Stranded`/`GraceElapsed` with authored `roles.strandedGraceSeconds` windows per visit, shed as allocate-then-depart (`Minted` then `Departure(..., shed)`) under the common `NextTransferId` allocator with fresh-key retries, `Retire` on home's `Stale`/`Released`, and generation-bound `follows` bindings. Verify against model laws (`AnUnansweredReturnStillShedsAfterTheGraceWindow`, `ShedAttemptsNeverReuseAKey`, `M2_TheGraceWindowAndTheShedReturnSurviveACrash`, `ABindingNamesTheFollowedGeneration`, `AForgedReturnToHomeIsStaleWhileTheCurrentCustodianKeepsCustody`).
7. **Recall and release.** Amend the model first so a `Pending` title becomes recallable once its destination misses the hop lease by the authored margin (and late answers to superseded hops are `Stale`), and home restarted without its checkpoint turns `NotMyTitle` into a recallable title. Implement `Recall` (from `Away` or expired `Pending`, with `Noticed` durable obligation per recall epoch), `Install` as release, and HUD notices. Verify Exit to hub from a partitioned host recalls only after the margin ([hub-and-saves](hub-and-saves.md) H14). Scarce companions whose title lives at a settlement domain wait for the [settlement door](open-items.md#settlement-trust-roles-and-revocation).
8. **Lifetime.** Widen reaping (`WorldInstanceHost.CustodyHeldBy`) to titles away, pending hops, in-doubt departures and shed images; make silo deactivation run the separation sweep before writing its final checkpoint (`WorldInstanceHost.Stop` already does); bound per-obligation retries by lease deadline; verify `Status` racing a delayed `Commit` across reconnects.
9. **Role drivers and disclosure.** Enforce `TryRoleVerdict` before stored grants (refusing body/Control/Mutate/Edit grants to role drivers), key driver runtimes by `(role, driverPin)`, route all instance-targeted reads (`body.where`) through one disclosure door, author `accept` default in `worlds/standard/`, and move the debug world's faerie onto registers.
10. **Debug world proof.** Have the faerie cross into the night painting and the garden and return home, with sweep companion signals and player HUD notices verified in captures.

## Open owner call

- When home answers `Pending` longer than a destination lease during an onward crossing, the player currently crosses alone and is told; whether the player should be able to wait at the door for the hop is a product call.

---

[Plans](README.md) · [Decisions](../decisions/companions.md) · [Hub and saves](hub-and-saves.md)
