# Portals in play

Player-placed, moving and cross-world doors authored as `.puck` rules over pooled bodies and latched door frames (never `upsertPlacement` in play). Static `portal.open` (`WorldPlacementPortal.Open`, `WorldPortalClosures`), `portal.gate` (`WorldPortalGate`), and followed-row door agreements (`worlds/standard/agreement.puck`) are built on static doors.

## Build order

1. **Live door frames.** Latch each moving door's current and previous frame once per tick; resolve `attach` door frames from the carrier body's full orientation; route crossing scan, opening layer and in-place map through the latched table; lift the validator refusal for attached doors; make state-bound door positions live teleports. *Check:* rule-posed and state-bound doors cross cleanly on the next tick and close into walls.
2. **Relative sweep.** Sweep bodies in the door's moving frame and carry velocity relative to the door; carrier + door on one body never cross. *Check:* moving door sweeping over a still body at three speeds crosses once and imparts door velocity.
3. **Scan broadphase.** Query body broadphase for bodies near each open door instead of scanning every body against every door; verify pair counts drop with a closed pool and two open doors.
4. **Any two faces.** Lift the up-preserving restriction on crossings, split velocity against arrival up, and smoothly right body attitude and camera view (floor-to-wall drop turns fall speed horizontal).
5. **Door layer for queries.** Compose a bounded multi-door segment walk (`doors` hop limit) for contact, `$los` sight and tether queries, carrying tether anchors across crossings.
6. **Casts, fit & `pose` at cast.** Add `casts` rows and `cast(...)` rule facts (surface hit, fit, edge slide, overlap rejection) and `pose` at cast so doors land flush.
7. **Surface traits.** Add solid surface trait lists + world default (decide whether traits replace or sit beside `grip`).
8. **Standard doors & gallery room.** Author `worlds/standard/doors.puck` (door pool, pair, socket, aim cast, placing rules) and the 5-station gallery room (gap, corner beam, floor-to-wall jump, moving panel, facing mirrors).
9. **Straddling images & far-side contact.** Compute on-demand straddling body images for projectiles and far-side ledge support while standing in an open glass.
10. **Many-doors cost reading.** Windowed RTX 4070 run over 0, 16 closed, and 2/8/16 open doors plus a moving panel (`world.budget`, `world.residency`, `world.rates`) to decide closed-door release policy and previous-frame corridor work.
11. **Opener-bound moving door & `gate`:** extend static opener/gate support to moving pooled doors and party admission.
12. **Sockets & door leases in one process:** extend static followed-row sockets to pooled doors posed by destination rules; pick the grant verb admitting offers.
13. **Two-process & Azure leases:** verify followed-row door leases with source killed mid-lease and destination killed mid-lease.
14. **Navigation edges through open doors:** expose open door pairs as `world.navigation route` edges and remove them when closed.
15. **Combat yard station & moon door:** sentries sighting/redirecting projectiles through pairs; valley-to-moon cross-gravity door (once owner approves content).
16. **Dynamic destination at opening:** allow opening a door onto a world address carried in the opener's identity facts, refusing unauthorized addresses by name.

---

[Plans](README.md) · [Cross-world](cross-world.md) · [Open items](open-items.md#next)
