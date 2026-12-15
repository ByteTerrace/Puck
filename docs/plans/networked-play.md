# Networked play work list

This finite work list consolidates the remaining unbuilt work for generated wire records and body replication, content-addressed remote content, remote machine and window relays, multi-seat clients with per-member identity proofs, and hosted guest lifecycle handling. Items are ordered for landing within three streams with explicit cross-stream dependencies by item number. An item's number is its name: a landed item's section goes, and the rest keep theirs. Delete this file when the last item lands. A threshold marked *(proposed)* is an agent's estimate the owner has not confirmed: an agent working its item asks the owner to confirm or change it before treating it as the bar.

## Settled

- **Byte-aligned exact deltas against a held stream image.** Wire values stay byte-aligned (bit-packed masks/booleans), fixed-point values travel as exact wrapping 64-bit differences checked against declared ranges, state and reliable events stay separate streams/records, and each reliable stream advances its one held image in the writer call that queues the record (verified by digests). Lossy encodings are barred from simulator-read state such as `FixedQuaternion`.
- **Reliable ordered streams over QUIC.** Networking uses reliable ordered streams without depending on unreliable delivery; `WorldInterestFrame` filters by disclosure first, ties body cadence across recipients, uses an authored `ExpressionProgram` weight + byte budget capped by the smaller of authority cap and recipient request, and reserves seat/event bandwidth first.
- **Checkpoints are atomic content-addressed manifests.** Population segments and body sections store content-addressed chunks without delta chains across captures, verified whole on restore.
- **Content travels by pin (`ContentResolver`).** Delivered documents hold no filesystem directories, resolving pins from live packages (`WorldContentIndex`), local `ContentAddressedStore`, and bounded per-authority caches (`WorldProjectionContent.AuthorityStore`, `CacheRetention.EnforceSets`) recomposing current deliveries to deny unauthorized pins.
- **Machines replay on the client; windows relay from the screen owner.** Watchable machines send recorded input tapes (`WorldMachineTape`) with periodic state digests (`WorldMachineRemote.Pictures` for server-encoded streams). Window sessions relay through the owning authority over the client's existing observation stream using private audience keys (`WorldDisclosureImages.Audience`).
- **Disconnect leases belong to admission.** An admission row fixes the staleness lease once at admission (`WorldRemoteAuthority.CloseObserved` waits out silence and cuts immediately on authority termination or credential revocation).
- **Per-member identity proof (challenge).** `WorldTransferReservationReply` issues per-member nonces stored on the transfer escrow lease (`WorldTransferEscrow`); commits sign `ChannelBinding.Bind` over the nonce, both transport key hashes, transfer key, and member id; `WorldAdmissionDoor.TryAdmit` verifies claims into `WorldGrants.TryAdmitVerifiedParticipant` without demoting failed claims to guests; credentials stay behind a provider-independent seat source; federated admission rows author guest counts (couch play 3, standard visitor 0).
- **One stream and mirror per client per world.** A multi-seat `--connect` client opens one union `WorldRecipientView` stream per distinct world tagging rows with per-seat visibility masks, sharing one mirror, residency, mesh store, and group byte budget while forwarding per-seat `WorldInputOwner` batches through `WorldTick.ApplyFederatedIntents`. Leaving hosts admit travellers as source guests until they answer the new host's own challenge. Policy choices (tethers, party transfer scope, split-screen framing, guest counts, co-seat caps) stay `.puck` data.
- **Route party spacing is data.** Route rows author party spacing so rank `r` follows `r` spacings behind rank 0 along the path/spawn heading (`WorldCommand.PoseSpawn`), while rank 0 presses panels and legacy C# crowd heuristics are deleted.

## What exists

- `WireRecordGenerator`, `[WireRecord]`, `WorldAuthorityCheckpointCodec` (11 structured `[WireRecord]` sections), and `WorldOwnBodyStream`/`WorldOwnBodyReceiver` (`[WireRecord(Deltas = true)] WorldOwnBodyImage` over `WorldPopulationEntryCheckpoint.Walk`) are built, while entity deltas still use `WorldFederationCodec.WriteEntity`/`ReadEntity` and the 8-slot `WorldBodyHistory` ring. `WorldSiloHost.CaptureRowsArmedByCadence` already staggers rows (one ready row per step) and encodes off-tick with quiescent-row reuse (`TryQueueCheckpoint`).
- `WorldPresentationRows`, `WorldDeliveryCursor.TryDeliverPresentation`/`TryDeliverPlacements`, `WorldDocumentManifest`, and `WorldDefinitionValidator.TryValidateDelivered` exist; non-presentation shape changes still deliver whole root-member manifests via `WorldDocument.DeliverPending`/`WorldOutputHub.DeliverDefinition`.
- `ContentResolver`, `WorldContentIndex`, `WorldProjectionContent`, `TextFontCatalogLimits.Delivered`, `FontAtlasGenerationLimits`, `WorldSeatInput.HoldsUnpublished`, `WorldMachineRelay` (`WorldMachineTape`/`WorldMachineReplica`), and self-world `WorldSessionRelay`/`WorldFederationProjectionSink` exist (`EmbedAudio` is deleted). `WorldSeatAuthorityRouter.CompareExchangeEntity`, `WorldPackageDocuments`, `WorldSeatPrediction`, `WorldStateDisclosure.Disclose`, `WorldPlacementDeal`, `WorldAdmissionDoor.NewChallenge`, and `galleryVisitorControls` exist.

## Stream 1: Wire codecs, body replication, and checkpoints

### 1. Generated exact body samples against a held stream image and gallery checkpoint round-trip
- **Delivers:** A generated `[WireRecord]` sample record replaces `WriteEntity`, `ReadEntity`, `WorldBodyImage`, `WorldBodyHistory`, and `WorldSnapshotReceiver` with one held image per reliable stream, derived change masks, digest verification, split state/event records, numbered repeated strings, sample-age stall counters, verified `WorldTravelerProjection` relay ordering, and `WorldAuthorityCheckpointCodec` gallery round-trip proof (establishing the measured replication bar on a 200-body crowd).
- **Done when:** On a 200-body moving debug-world crowd, `world.tick.interest-bytes` per `world.tick.interest-bodies` falls `>= 5x` with exact digests across stalled/delayed readers, `WorldFederationCodec` removes the 8-slot ring ack, disclosure laws stay green, and gallery-root checkpoint capture/restore produces an identical state hash.
- **Touches:** `WireRecordGenerator`, `WorldFederationCodec`, `WorldBodyHistory`, `WorldSnapshotReceiver`, `WorldOwnBodyStream`, `WorldTravelerProjection`, `WorldAuthorityCheckpointCodec`.
- **After:** none.

### 2. Row-level document manifest delivery
- **Finding:** A live `world.load worlds/gallery/gallery.puck force` from a small World sends a 36,083,705-byte rebuild. The 16 MiB limit in `WorldFrameCodec.MaxPayloadBytes` rejects it with `PayloadTooLarge`. The original World keeps running. A direct gallery boot succeeds.
- **Delivers:** Shape and definition changes travel as row records encoded once per audience and audio/assets resolve strictly by content pins instead of sending whole root-member `WorldDocumentManifest` payloads per sink.
- **Done when:** On a debug-world loopback pair booting matching packages, initial delivery bytes equal the manifest size, a single-row `world.row.set` edit sends bytes proportional to that row per sink with no record exceeding one row.
- **Touches:** `WorldDocument`, `WorldOutputHub`, `WorldDeliveryCursor`, `WorldDocumentManifest`, `WorldDisclosureImages`, `IClientSink`.
- **After:** 1.

### 3. Interest priority, unembodied anchors, hysteresis, and per-stream byte budgets
- **Delivers:** `WorldInterestFrame` adds authority-granted spectator anchors, hysteresis enter/leave radii, authored `ExpressionProgram` priority weights in `worlds/standard/`, priority accumulators, body-tied send cadence, and per-stream byte budgets capped by recipient requests with reserved shares for seats, events, and scope changes.
- **Done when:** Tests verify boundary-oscillating bodies stop churning, unembodied anchored spectators receive disclosed bodies, send age stays bounded, hidden-state variants produce identical wire bytes and ticks, and seat answers retain reserved bandwidth beside portal views.
- **Touches:** `WorldInterestFrame`, `WorldRecipientView`, `WorldDisclosureImages`, `worlds/standard/`.
- **After:** 1.

### 4. Digest-first own-body continuation, pin-resolved client prediction, and cross-machine/loopback join fixes
- **Delivers:** `WorldInputAnswer` sends an 8-byte slot digest on match and changed section deltas on mismatch; `WorldSeatPrediction` resolves target world documents by content pin (`WorldProjectionContent`) instead of `WorldPackageDocuments`; and confirmed defects are resolved—fixing cross-machine `gallery-quick` carrier restores and authority clock lag, loopback remote driving shortfall, plain `--connect` default-namespace refusal, and pre-admission filtered mesh composition.
- **Done when:** Undisturbed remote seats hold zero rollbacks with 8-byte input answers, late inputs converge in one rollback, private continuation bytes never leak to non-owners, `puck benchmark --route gallery-quick --remote local --headless --jitter-ms 250 --seats 4` arrives on every chapter in quiet tick counts across seeds, and loopback/4070-to-Steam-Machine remote play holds clock sync and driving response.
- **Touches:** `WorldInputAnswer`, `WorldOwnBodyStream`, `WorldOwnBodyReceiver`, `WorldSeatPrediction`, `WorldPackageDocuments`, `WorldClient`, `WorldServer`.
- **After:** 1.

### 5. Remaining hand-written wire codecs onto `[WireRecord]`
- **Delivers:** Hand-written submission, federation, replay, peer-wire, and authority-store codecs (`WorldSubmissionCodec`, `WorldFederationCodec`, `WorldReplaySnapshot`, `WorldWireCodec`, `WorldPeerWireFormat`, `WorldAuthorityStoreWireCodec`) convert to generated `[WireRecord]` definitions outside explicit external-format escapes.
- **Done when:** All serialization round-trip and protocol fuzz laws pass with zero remaining hand-written binary record encoders outside external formats.
- **Touches:** `WorldSubmissionCodec`, `WorldFederationCodec`, `WorldReplaySnapshot`, `WorldWireCodec`, `WorldPeerWireFormat`, `WorldAuthorityStoreWireCodec`.
- **After:** 1.

### 6. Content-addressed checkpoint chunk manifests
- **Delivers:** Silo cadence and on-demand checkpoints store unchanged population segments and body sections as deduplicated chunk pins inside `ContentAddressedStore` referenced by an atomic manifest rather than encoding monolithic blobs.
- **Done when:** Idle silo cadence captures write only changed chunks alongside the manifest, and interrupted checkpoint writes restore the preceding complete manifest with an identical state hash.
- **Touches:** `WorldSiloHost`, `WorldAuthorityCheckpointCodec`, `ContentAddressedStore`.
- **After:** 1.

## Stream 2: Remote content, machines, relayed windows, and leases

### 7. Complete pin-based content resolution, unified content fetch, and remote-seat pause checks
- **Delivers:** Directory-loaded documents resolve assets uniformly through `ContentResolver` (removing `WorldTextCatalog` directory closures), `WorldProjectionPrototypeFetch` is generalized across asset families, remote-seat input pause under held sticks and stick-to-apply tick lag are verified, and windowed hosts render delivered fonts.
- **Done when:** Staged debug-world client runs report resolved world text via `world.nesting` with zero fetches when both processes boot one package, and headless pair checks confirm pause under held stick and single-tick immediate-send latency (`WorldSeatInput.HoldsUnpublished`).
- **Touches:** `WorldTextCatalog`, `ContentResolver`, `WorldProjectionPrototypeFetch`, `WorldPeerHost`, `WorldForwardedAuthority`, `WorldClient`, `WorldSeatInput`.
- **After:** none.

### 8. Remote machine pin assets, sight-based subscriptions, and live coupled-link capture
- **Delivers:** `WorldMachineHost.BeginCaptureReplica` emits asset pins resolved via `ContentResolver` instead of inline cartridge bytes; clients subscribe only to visible machines (`WorldPortalVisibility`); and coupled machine pairs capture as single units instead of returning unavailable.
- **Done when:** Loopback pair tests show zero digest mismatches during live pad presses, live cartridge swaps replicate to client screens, sight culling stops off-screen machine tape traffic, and `WorldMachineRemote.Hidden` machines open zero subscriptions.
- **Touches:** `WorldMachineHost`, `WorldMachineRelay`, `ContentResolver`, `WorldPortalVisibility`.
- **After:** 7.

### 9. Cross-world window and sky-layer multiplexing on `WorldSessionRelay`
- **Delivers:** `WorldSessionRelay` multiplexes cross-world session relays (including destination authorities reached over traveller streams) and sky layers across `IWorldForwardedAuthority.StreamProjectionAsync`, filtering `ObservingSites` to screens present in each recipient's delivered projection and fetching foreign creations through the relay.
- **Done when:** Two-host runs of `worlds/debug/labs/` and `worlds/moon/` render moon door glass and skies live via `world.nesting`, shared audiences add zero extra compositions, connection count stays flat, revoking screen sight sends a terminal cut, and foreign pinned assets fetch through the relay.
- **Touches:** `WorldSessionRelay`, `WorldFederationProjectionSink`, `WorldForwardedAuthority`, `WorldDisclosureImages`.
- **After:** 7.

### 10. Disconnect leases on observed streams
- **Delivers:** `WorldAdmissionEntry` adds an authored disconnect `lease` (default zero) checked by `WorldRemoteAuthority.CloseObserved` so observed mirrors survive brief transport silence, swap seamlessly on reconnect within the lease, and withdraw immediately on expiry, revocation, or authority terminal cut.
- **Done when:** Tests verify mirrors hold across listener pauses shorter than the lease, withdraw when expired or credentials are revoked, and seamlessly rebind on reconnection within the lease window.
- **Touches:** `WorldAdmissionEntry`, `WorldRemoteAuthority`, `WorldFederationCodec`.
- **After:** 9.

### 11. Picture-streamed remote machines (`WorldMachineRemote.Pictures`)
- **Delivers:** Authorities encode screen frames and timestamped audio once per broadcast for machines authored as `WorldMachineRemote.Pictures` and stream them to all watching viewers with zero extra encodes per additional viewer.
- **Done when:** A loopback test with a `Pictures`-authored machine renders video and audio on multiple viewers with zero replica images/tapes sent and exactly one server encode per frame.
- **Touches:** `WorldMachineRemote`, `WorldMachineRelay`, `WorldMachineHost`, `WorldClient`.
- **After:** 8.

## Stream 3: Multi-seat client, identity proofs, and guest lifecycle

### 12. Per-member challenge identity proof and authored guest counts
- **Delivers:** `WorldTransferReservationReply` and `WorldTransferEscrow` store per-member admission nonces; commits carry signed claims (`ChannelBinding.Bind`) or nonce-bound OAuth tokens verified through `WorldAdmissionDoor.TryAdmit` / `WorldGrants.TryAdmitVerifiedParticipant` without demoting failed proofs to guests; and federated admission rows configure guest counts (couch play 3, standard visitor 0).
- **Done when:** Multi-seat tests land 4 pinned seats under 4 distinct identities, refuse an unpinned key while admitting valid seats, and fail replayed or swapped member claims at the challenge check.
- **Touches:** `WorldTransferEscrow`, `WorldTransferLeaseCheckpoint`, `WorldAdmissionDoor`, `WorldAdmissionEntry`, `WorldGrants`, `WorldServer`, `WorldConnectionAuthentication`.
- **After:** none.

### 13. One observation stream and mirror per client per world, onward handoff, seat-masked panes, per-viewport destinations, and local disclosure

**Finding.** Under concurrent verification and a debug World bake, `ATravelerWalksToAThirdProcessAndBackOnOneObservation` observed three document openings for two handoffs. It reported no stream cut, closure or refusal. All six traveler laws passed in isolation. Record projection queue lapses alongside the stream generation on recurrence to distinguish an overflow re-prime from a duplicate handoff.

- **Delivers:** `WorldFederationRequest` bundles route credentials per client per world into one union `WorldRecipientView` stream with per-row seat visibility masks and per-client member caps; onward single-seat handoffs keep co-seats uninterrupted while upgrading the moved seat from guest on challenge reply; per-viewport screen destinations allow seat-specific portal/panel views; and the confirmed defect where authority-local views draw hidden card hands and diegetic game-station prompts face up is fixed by filtering local views by `WorldStateDisclosure.Disclose` and `SdfMeshAudience`.
- **Done when:** 4 co-located remote seats open 1 observation stream and 1 client mirror near 1-seat egress, onward handoffs trigger 0 re-primes on the origin host, capped secret worlds refuse a second co-seat, split-screen local and remote views show hidden card hands only in their owning panes, and 4-pane routes support independent per-viewport portal targets.
- **Touches:** `WorldFederationCodec`, `WorldRecipientView`, `WorldSeatAuthorityRouter`, `WorldStateDisclosure`, `WorldPlacementDeal`, `SdfMeshAudience`, `WorldViewGraphHost`, `worlds/standard/games/cards/card-station.puck`.
- **After:** 3, 12.

### 14. Authored route party spacing and 4-seat benchmark bar
- **Delivers:** Route rows declare party spacing (`worlds/standard/` default) so seat rank `r` follows `r` spacings behind rank 0 along path and spawn headings (`WorldCommand.PoseSpawn` distance) with rank 0 alone pressing panels, deleting `WorldSeatDriver`'s C# crowd heuristics (`ResolvePartyHoldSpot`, `SpotClaimed`, `TryYieldAtPoint`) and `WorldBenchmarkCommandModule`'s staggered start, while verifying long-run `world.tick.federated-restarts == 0`.
- **Done when:** On the RTX 4070 with 4 seats at 2560x1440 (`gallery-quick --remote local --seats 4`), `host.frames` holds >= 60 FPS across four nested panes, every chapter arrives with `world.tick.federated-restarts == 0`, and legacy C# crowd heuristics are removed.
- **Touches:** `WorldSeatDriver`, `WorldBenchmarkCommandModule`, `WorldCommand`, `worlds/standard/`, `worlds/debug/`.
- **After:** 4, 13.

### 15. Hosted deployment guest lifecycle, route retirement, crash recovery, and gallery panel controls
- **Delivers:** Wires `panelControls` (`worlds/standard/panel.puck`) into `galleryVisitorControls`; updates `IssuedKeySigningOracle` to accept root replacements without restarting clients; adds group-owned guest progress persistence and multi-hop guest rewind tests; proactively retires upstream traveller routes instead of waiting for `WorldFederationRefusal.TravelerUnknown`; buffers `WorldDeferredForwardedAuthority.SetPresence` and `TellRetired` until bound; brings open-world disconnected seats home cleanly alongside closed groups (`WorldInstanceHost.ReturnSeatHome`, `ReturnEndedSeats`); logs crossing retirements in `WorldInstanceHost.RecoverCrossings`; and verifies live guest landing on the Azure deployment from the RTX 2060 warm player build.
- **Done when:** Multi-hop guest rewind, proactive two-hop retirement, buffered presence, post-return refusal, crash recovery with interleaved retirements, and root-rotation laws all pass, portal panels accept visitor input in `worlds/gallery/`, and the RTX 2060 warm player install joins the hosted Azure authority (play.puck.byteterrace.com, port 7825) with a landed body.
- **Touches:** `worlds/standard/panel.puck`, `worlds/gallery/building/root.puck`, `IssuedKeySigningOracle`, `WorldPeerHost`, `WorldInstanceHost`, `WorldDeferredForwardedAuthority`, `WorldRemoteAuthority`, `WorldReleaseCutoverLawTests`.
- **After:** 12.

---

[Engine manual](../README.md) · [Companion app](companion-app.md) · [Building in play](building-in-play.md)
