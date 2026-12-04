# Replication and the wire

One generated wire definition (`WireRecordGenerator`, `[WireRecord]`) for codecs, exact quantized deltas, digests, and interest-budgeted streams. Steps 1–2 (generator + checkpoint codec conversion, leaving only the envelope hand-written) and `WorldOwnBodyStream` / `WorldOwnBodyReceiver` are built.

## The build order

3. **Exact samples against a held image (`body-samples`).** Replace `WriteEntity`, `ReadEntity`, `WorldBodyImage.Encode`, `WorldBodyHistory` and `WorldSnapshotReceiver` with a generated exact sample record, one held image per reliable stream (no 8-sample ring or per-snapshot ack), derived change masks, record digest checks, split state vs event records, numbered repeated strings, and generated field-cell observations (reusing `WorldOwnBodyStream`). *Check:* `world.tick.interest-bytes` / `world.tick.interest-bodies` falls `>= 5x` on a 200-body crowd; delayed/stalled readers reconstruct exact digests; disclosure harness stays green.
4. **Rows as records (`row-records`).** Deliver shape changes as row records rather than whole compact JSON definitions. *Check:* a one-row edit delivers bytes proportional to the row per sink.
5. **Interest under a budget (`interest-budget`).** Add authority-granted anchor, hysteresis radii, authored priority program in `worlds/standard/`, priority accumulator, body-tied cadence and per-stream byte budget (`WorldInterestFrame`). *Check:* boundary-oscillating body stays stable; unembodied spectator with anchor receives bodies; age stays bounded; hidden-state variants yield identical bytes and send ticks; seat answers keep reserved share beside portal views.
6. **The seat's continuation (`seat-continuation`).** Short design first (step placement, read set, prediction admission), then digest-first `WorldInputAnswer` (8-byte digest when matching, sections on mismatch) and client replay. *Check:* undisturbed remote seat matches authority section digests with zero rollbacks; late input or push causes one converging rollback; no other recipient receives the continuation.
7. **The links (`wire-links`, code size step 4).** Convert remaining hand-written submission, federation control, replay and peer codecs, JSON unions (`WorldSubmissionCodec`), tape leaves, and masked 32-lane intents (`WorldGrantWire` and `WireWriter.BeginBlock` are already in). *Check:* zero hand-written wire codecs outside external-format escapes.
8. **Bodies as anchors (`body-anchors`, conditional).** Build only if step 3's histogram shows near-zero second-order residuals for steady motion.
9. **Checkpoint chunks (`checkpoint-chunks`).** Replace monolithic step-thread checkpoint writes with a manifest of content-addressed chunks (`ContentAddressedStore`) written off the step thread. *Check:* idle silo cadence writes a fraction of full size; interrupted publish restores prior manifest with exact state hash.
10. **Compression, measured (`wire-compression`).** Benchmark raw vs per-frame zstd vs trained-dictionary zstd vs persistent stream on held-out post-delta sessions by size bucket; enable only where held-out bytes fall after headers.
11. **Transport lanes (`stream-lanes`, conditional).** Add stall instrumentation with step 3; split stream classes or pursue msquic datagrams only if injected-loss measurements (1–3% loss at 50–300 ms) show material sample-age stalls.

## Key measurements & open decisions

- **Step 3 sets the replication bar:** measure bytes/moving-body/sample, Mbps at 200 visible moving bodies, register share, per-member change frequency, first/second-order delta histograms, attitude-from-heading frequency, and ack-lag full-table cliff before setting the working bar.
- **Step 5/6/9/10/11 counts:** cross-recipient encoding reuse, priority work at 1,000 recipients × 200 candidates, digest match/rollback rate, chunk write bytes, held-out compression buckets, and sample age under loss.
- **Lead check:** confirm computing a wire format identity at handshake from `[WireRecord]` definitions (never recorded, no gate) fits the no-recorded-fingerprints ruling.

---

[Plans](README.md) · [Code size](code-size.md) · [Disclosure](disclosure.md) · [Open items](open-items.md#transfers-federation-and-server) · [Decisions](../decisions/worlds-and-federation.md#the-wires-transport-lane)
