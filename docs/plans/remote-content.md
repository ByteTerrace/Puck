# A hosted world on a client

Remote client play against a separate authority: input streams, pin-resolved content, manifest document delivery, remote machines, relayed session windows and disconnect leases.

Built: `puck_world_start` pair options (step 1), non-blocking remote seat input with epoch restart (step 2), `ContentResolver` / `WorldContentIndex` pin resolution and bounded fetches for fonts, prototypes, audio rows and voice sample sets (step 3 partial), root-member document manifests (step 4 partial), `WorldAdmissionEntry.Admits` visitor/session split and idle boot-world pause (step 5), `WorldMachineTape` / `WorldMachineReplica` input-replayed remote machines with `machines[].remote` (step 6 partial), and `$self` painting mirror relays (`WorldSessionRelay`, step 7 partial).

## The build order (remaining work)

- **Step 2 follow-up:** test pause under held stick on the headless pair; check whether sending seat input immediately on change (rather than waiting for the next delivery) halves the one-delivery-interval push lag.
- **Step 3 remainder (content by pin):**
  - Move machine content onto pin resolution through `ContentResolver` (removing inline cartridge bytes from machine replica images).
  - Have directory-loaded documents read pinned rows through `ContentResolver` too (taking no directory path) and rename `WorldProjectionPrototypeFetch` to a general content-fetch name.
  - Verify delivered text rendered on a windowed host.
- **Step 4 remainder (row-level manifest):** refine document delivery from root-member granularity down to individual rows so `world.row.set` delivers bytes proportional to the edited row; run the row-edit check on the debug-world pair.
- **Step 6 remainder (machines):**
  - Replace inline cartridge bytes in `WorldMachineHost.BeginCaptureReplica` with content pins resolved through the client store.
  - Add per-viewer sight subscription (`WorldPortalVisibility`) so only watched machines relay.
  - Capture live coupled machine links as a unit instead of sending `Unavailable`.
  - Run pad-press, cartridge-swap and windowed visual checks on the loopback pair.
- **Step 7 remainder (cross-world windows):**
  - Multiplex cross-world session relays (a second sink on the destination authority over the traveller's stream) and sky layers onto `WorldSessionRelay`.
  - Filter the session table to screens whose placement the recipient's projection actually carries.
  - Run windowed visual, second-client shared-relay and revocation-cut checks.
- **Step 8 (disconnect lease):** keep the client's mirror live across brief transport silence up to the authored lease without withdrawal; replace the stream seamlessly on reconnect within the lease; withdraw immediately on expiry or an authority terminal revocation cut.
- **Step 9 (machines shown as pictures):** encode frames and timestamped audio once on the authority for machines authored `remote: Pictures` (or unable to checkpoint/replay deterministically) and stream to all watching viewers with zero extra encodes per viewer.

## Open questions

- Confirm which debug-world machine engines cannot checkpoint or differ across CPUs (step 6).
- Pick the picture stream codec from existing recording codecs by measured cabinet bytes (step 9).
- Decide in [disclosure](disclosure.md) whether a disclosed replica carries rules whose reads are withheld.
- Confirm whether `observe all` on a visitor admission row is refused at validation or governed by `kinds`.
- Run the windowed capture set (press, cabinet, chess screen, gallery painting) and remote frame-bar leg ([benchmark](benchmark.md#what-the-lead-runs)).

---

[Plans](README.md) · [Multi-seat client](multi-seat-client.md) · [Replication](replication.md) · [Open items](open-items.md#transfers-federation-and-server)
