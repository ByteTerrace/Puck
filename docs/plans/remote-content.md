# A hosted world on a client

Remote client play against a separate authority: input streams, pin-resolved content, manifest document delivery, remote machines, relayed session windows and disconnect leases.

Built: `puck_world_start` pair options (step 1), non-blocking remote seat input with epoch restart (step 2), `ContentResolver` / `WorldContentIndex` pin resolution and bounded fetches for fonts, prototypes, audio rows and voice sample sets (step 3 partial), root-member document manifests (step 4 partial), `WorldAdmissionEntry.Admits` visitor/session split and idle boot-world pause (step 5), `WorldMachineTape` / `WorldMachineReplica` input-replayed remote machines with `machines[].remote` (step 6 partial), and `$self` painting mirror relays (`WorldSessionRelay`, step 7 partial).

## The build order (remaining work)

- **Step 2 follow-up:** test pause under held stick on the headless pair; check whether sending seat input immediately on change (rather than waiting for the next delivery) halves the one-delivery-interval push lag.
- **Step 3 remainder (content by pin):**
  - Move machine content onto pin resolution through `ContentResolver` (removing inline cartridge bytes from machine replica images).
  - Have directory-loaded documents read pinned rows through `ContentResolver` too (taking no directory path) and rename `WorldProjectionPrototypeFetch` to a general content-fetch name.
  - Verify delivered text rendered on a windowed host.
  - *Check:* with the debug world staged, on the client `world.nesting` reports that the world's text resolves, and a counter reads content found in the package, found in the store and fetched, with no fetch when both processes boot one package.
- **Step 4 remainder (row-level manifest):** refine document delivery from root-member granularity down to individual rows so `world.row.set` delivers bytes proportional to the edited row. *Check:* on the debug-world pair the first document delivery's bytes, counted per stream, are the manifest's size when both processes boot one package; a one-row edit (`world.row.set`) delivers bytes in proportion to the row; no record exceeds one row.
- **Step 6 remainder (machines):**
  - Replace inline cartridge bytes in `WorldMachineHost.BeginCaptureReplica` with content pins resolved through the client store.
  - Add per-viewer sight subscription (`WorldPortalVisibility`) so only watched machines relay.
  - Capture live coupled machine links as a unit instead of sending `Unavailable`.
  - *Check:* on the client `world.nesting` shows each machine screen with its source and no fault; counters read one image per watched unit, and replayed steps equal to the authority's for the same span; digest differences read zero across a run in which a pad is pressed at a cabinet; a cartridge swap on the authority shows on the client's `screen.state`; a machine authored as not shown opens no subscription. The pad press, the cartridge swap and the windowed look are still to run on the loopback pair.
- **Step 7 remainder (cross-world windows):**
  - Multiplex cross-world session relays (a second sink on the destination authority over the traveller's stream) and sky layers onto `WorldSessionRelay`.
  - Filter the session table to screens whose placement the recipient's projection actually carries.
  - *Check:* on the client `world.nesting` lists each painting's session with its destination; relays opened equal the distinct scenes, and the authority's connection count does not rise when a relay opens; a second client watching the same painting adds no composition on the authority, counted; revoking the traveller's sight of a screen ends its relay with a terminal cut, counted; a creation only the destination names is fetched through the relay. The windowed look, the second client and the revocation cut are still to run.
- **Step 8 (disconnect lease):** keep the client's mirror live across brief transport silence up to the authored lease without withdrawal; replace the stream seamlessly on reconnect within the lease; withdraw immediately on expiry or an authority terminal revocation cut. *Check:* with the authority's listener stopped for less than the lease the client's mirror keeps its delivery, and for longer it is withdrawn; a reconnection inside the lease replaces the stream without a withdrawal; a credential revoked on the authority withdraws the client's mirror at once.
- **Step 9 (machines shown as pictures):** encode frames and timestamped audio once on the authority for machines authored `remote: Pictures` (or unable to checkpoint/replay deterministically) and stream to all watching viewers with zero extra encodes per viewer. *Check:* a machine authored that way shows on the client with no image or input record sent, counted; a second viewer adds no encode.

Order: step 8 needs step 7, and step 9 needs step 6.

## Open questions

- Confirm which debug-world machine engines cannot checkpoint or differ across CPUs (step 6).
- Pick the picture stream codec from existing recording codecs by measured cabinet bytes (step 9).
- Decide in [disclosure](disclosure.md) whether a disclosed replica carries rules whose reads are withheld.
- Confirm whether `observe all` on a visitor admission row is refused at validation or governed by `kinds`.
- Run the windowed capture set (press, cabinet, chess screen, gallery painting) and remote frame-bar leg ([benchmark](benchmark.md#what-the-lead-runs)).

---

[Plans](README.md) · [Multi-seat client](multi-seat-client.md) · [Replication](replication.md) · [Open items](open-items.md#transfers-federation-and-server)
