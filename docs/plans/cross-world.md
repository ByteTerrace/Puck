# Cross-world interaction

Seeing, crossing, reading and acting across federated worlds (`WorldStateFollow`, `WorldAdjacency`, `portal.open`, `portal.gate`, `FixedConicOrbit`, `GravityTide`). Settled design lives in [worlds-and-federation decisions](../decisions/worlds-and-federation.md#reading-and-acting-across-worlds).

Note: interactions proven on the old debug world (`experimental/debug-world/`) must be rebuilt in live worlds (`worlds/debug` and the moon package) before counting as built again.

## Open cross-world interactions

1. **Articulated body across a joined seam (`WorldAdjacencySceneEmitter`).** Root poses resolve across a border today, but articulated part poses and sizes inside the seam band still need the neighbour's live stamp state. *Check:* capture a moving articulated body from both sides of a ground seam.
2. **Crossing pre-start.** Hold a seam neighbour's routed residency warm while a seat is inside the adjacency approach band using `SdfFrameContent.DemandViews` (handing the neighbour endpoint to the presenter before crossing and letting `WorldScreenBinder` step a demand-only scene). *Check:* `world.residency` shows the moon's routed residency planned ahead of crossing with zero residency creation on the crossing frame.
3. **Pooled moving doors & remote door leases.** Static `portal.open` / `portal.gate` / followed-row agreements exist; pooled moving doors on bodies and two-process kill-mid-lease scenarios live in [portals in play](portals-in-play.md#build-order).
4. **Addressed cross-world actions.** Followed rows handle unattributed state changes (day, beacon switch); actions carrying who acted (attacks, gifts) wait for cross-authority interaction settlement.

## Physics & celestial worlds (open items)

Built: gravity area forms, blending/state-bound areas, `timedMove` launches, `FixedConicOrbit` rails, delayed `follows`, `GravityTide`, and `WorldRenderLightSource` stars as worlds. Open:
1. **Leave rails with velocity & fit new orbit.** Wire `FixedConicOrbit.TryFit` / `TryScalePeriod` on rejoin, store fitted orbit elements in a taped state row (so checkpoints/replays preserve them), and add a body velocity door so leaving rails preserves orbital velocity.
2. **Valley sun dimming & eclipses.** Allow the valley's two-track key light (`day` × `altitude`) to multiply by followed `sunLight` so `sun.switch 0` dims the valley after light-travel delay; author planetary eclipse attenuation from orbital phases.
3. **Checkpoint in-flight delayed follows.** Persist pending delayed-follow queues in authority checkpoints so a restore delivers values at the exact tick an unrestored run does.
4. **Numeric laws.** Add `Puck.Maths.Tests` / `Puck.Physics.Tests` laws for `FixedConicOrbit` Kepler residuals, fit round-trips, and `GravityTide` against exact pull differences.
5. **Stars as worlds (folded from retired stars plan):**
   - Author multi-star lighting composition, eclipse shadows across federated star worlds, and star-world proximity heat/radiation hazards as rules over followed rows.
   - Verify star sky-layer appearance and light-delay transitions in windowed captures across valley, moon and outpost.
6. **Simulation attention & stepping cadence (folded from retired simulation-attention plan):**
   - Gate world stepping by authoritative occupancy/attention (seats, active followed-row subscribers, pending crossings — never presentation viewers) so unobserved federated worlds hibernate cleanly on closed-form clocks/orbits.
   - Measure step-catchup bounds and wakeup latency on crossing into a hibernated moon or star outpost.
   - Verify remote topology (`puck benchmark --route gallery --remote local`) with doors, beacons and planetoid feel in windowed D3D12/Vulkan passes.

---

[Plans](README.md) · [Valley and moons](valley-and-moons.md) · [Portals in play](portals-in-play.md) · [Decisions](../decisions/worlds-and-federation.md)
