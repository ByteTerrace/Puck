# A multi-seat client

Four local seats on one `--connect` client joined to remote authorities under per-seat identities, sharing one world replica per distinct world. Built: step 1 (`TransferScope.Party` boot join and per-seat input routing on `WorldSeatAuthorityRouter`), per-run session-qualified client authority identities (`<domain>/<subject>/<session>`), deterministic stream-liveness reconnect-grace retirement (`ReclaimExpiredParks`), jittered peer delivery schedule (`--peer-jitter-ms`/`--peer-jitter-seed`), authority-state remote seat judging (`WorldSeatSenses`, `PoseSpawn`), and first-pass own-body prediction (`WorldSeatPrediction`, `WorldOwnBodyStream`).

## Open steps

1. **Step 1 remaining checks:** verify `world.tick.federated-restarts == 0` over a long run and run the four-seat benchmark on `worlds/debug`.
2. **Step 2 — Per-member identity proof.** Add per-member nonces to `WorldTransferReservationReply` (stored on the escrow lease), bind each seat's signed claim over `ChannelBinding.Bind(nonce, transportKeys, transferKey, memberId)` in the commit, verify through `WorldAdmissionDoor.TryAdmit` (never demoting a failed claim to guest), add a seat credential source (`--federation-key-file` style per seat, plus nonce-bound OAuth when supported), and add authored `guests` count on federated-authority admission rows (`worlds/standard/` default 0, couch-play template 3). *Check:* 4 pinned seats land under 4 identities; unpinned key fails while others land; replayed or swapped member claim fails challenge.
3. **Step 3 — One stream and mirror per world.** Extend `WorldFederationRequest.ObserveTraveler` to a set of route credentials per client per world; compose a union `WorldRecipientView` tagging each disclosed row with a seat visibility mask; share one client mirror, residency, mesh store and group byte budget (`WorldInterestFrame`) across co-located seats; withdraw rows whose mask empties on departure. *Check:* 4 co-located seats open 1 observation and 1 mirror with near-1-seat delivery bytes; private row carries only its entitled seat's bit.
4. **Step 4 — Onward handoff of one seat.** When one seat crosses from host A to host B, leave the other three seats' stream untouched without re-priming; host B admits the seat as A's guest until the seat answers B's challenge on the new routed lane. *Check:* 2 streams open, 0 re-primes on host A, leaving seat upgrades to its own grants on host B.
5. **Step 5 — Seat-masked presentation & authored caps.** Filter presentation panes by seat visibility masks, add per-client member caps on admission rows (for worlds requiring secrecy between co-seats), and ship standard templates. *Check:* windowed leg shows private row only in its entitled pane; capped world refuses second co-seat by name.
6. **Own-body prediction follow-ups (decision 9):**
   - Resolve non-boot crossed worlds (garden, city, moon) from the package by content pin so `WorldSeatPrediction` predicts across crossings, not just the boot world.
   - Move `WorldOwnBody` to digest-first answers ([replication](replication.md#the-build-order) step 6) and confirm `puck benchmark --route debug --remote local --headless --jitter-ms 250 --seats 4` arrives on every chapter across seeds.
7. **Authored route party spacing (decision 10):** add party spacing to route rows (`worlds/standard/` default) so seat rank `r` follows `r` spacings behind rank 0 along the path/spawn heading (`WorldCommand.PoseSpawn` distance) and rank 0 alone presses buttons; delete `WorldSeatDriver` C# crowd heuristics (`ResolvePartyHoldSpot`, `SpotClaimed`, `TryYieldAtPoint`) and staggered starts.

---

[Plans](README.md) · [Remote content](remote-content.md) · [Replication](replication.md) · [Open items](open-items.md#a-multi-seat-client)
