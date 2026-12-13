# Cross-world interaction

Seeing, crossing, reading and acting across federated worlds (`WorldStateFollow`, `WorldAdjacency`, `portal.open`, `portal.gate`, `FixedConicOrbit`, `GravityTide`). Settled design lives in [worlds-and-federation decisions](../decisions/worlds-and-federation.md#reading-and-acting-across-worlds).

Note: interactions proven on the old debug world (`experimental/debug-world/`) must be rebuilt in live worlds (`worlds/debug` and the moon package) before counting as built again.

## Open cross-world interactions

1. **Articulated body across a joined seam (`WorldAdjacencySceneEmitter`).** Root poses resolve across a border today, but articulated part poses and sizes inside the seam band still need the neighbour's live stamp state. *Check:* capture a moving articulated body from both sides of a ground seam.
2. **Crossing pre-start.** Hold a seam neighbour's routed residency warm while a seat is inside the adjacency approach band using `SdfFrameContent.BorrowedDemand` (handing the neighbour endpoint to the presenter before crossing and letting `WorldScreenBinder` step a demand-only scene), so the crossing frame plans no residency and the moon crossing's hitch goes. *Check:* `world.residency` shows the moon's routed residency planned ahead of crossing with zero residency creation on the crossing frame.
3. **Pooled moving doors & remote door leases.** Static `portal.open` / `portal.gate` / followed-row agreements exist; pooled moving doors on bodies and two-process kill-mid-lease scenarios live in [portals in play](portals-in-play.md#build-order).
4. **Addressed cross-world actions.** Followed rows handle unattributed state changes (day, beacon switch); actions carrying who acted (attacks, gifts) wait for cross-authority interaction settlement.
5. **A seam's neighbour started by approach.** A seam is a standing read and starts nothing ([decision](../decisions/worlds-and-federation.md#who-a-follower-follows-and-what-a-read-starts)), so the moon reached from the world-link lab sees no planet across its seam until a body crosses and starts it. Item 2's approach band is where a seam should start its neighbour: a seat inside the band is about to arrive. *Check:* on the moon booted from the world-link lab, a seat descending toward the seam sees the planet appear before it crosses, and `world.instance.status` shows the debug world started by the approach, not by the moon's boot.
6. **A remote leader read without a link.** A standing read of a destination a remote authority serves reads it only once something here has connected to that authority, since learning that a document is remote needs its admission. Carry the remote endpoint where a standing read can see it without admitting the document (the reference row, or an admission kept for reads), so a follower reads a remote leader that runs whether or not anyone travelled there. *Check:* a follower whose leader runs in another process adopts its value with no door or traveller between them.
7. **The mouse hole.** The lead owns it: a gallery exhibit, flat to look at, whose surface shows the side-on world, [Undermoon](../../worlds/concept/undermoon/README.md), which the Steam Machine builds as a dedicated world (its own open work is in its README). Entering it flattens the player's avatar (a form and look switched by register) across a portal into that world, and leaving restores it. Undermoon's camera is a perspective one, since a side-on view's depth layers move against each other only under perspective; an authored orthographic projection stays unbuilt (today only shadows project orthographically). *Check:* a player plays the side-on world at its own rate inside the gallery's frame bar, and the crossing reads with no explanation.

## Physics & celestial worlds (open items)

1. **Leave rails with velocity & fit new orbit.** Wire `FixedConicOrbit.TryFit` / `TryScalePeriod` on rejoin, store fitted orbit elements in a taped state row (so checkpoints/replays preserve them), and add a body velocity door so leaving rails preserves orbital velocity.
2. **Valley sun dimming & eclipses.** Allow the valley's two-track key light (`day` × `altitude`) to multiply by followed `sunLight` so `sun.switch 0` dims the valley after light-travel delay; author planetary eclipse attenuation from orbital phases.
3. **Numeric laws.** Add `Puck.Maths.Tests` / `Puck.Physics.Tests` laws for `FixedConicOrbit` Kepler residuals, fit round-trips, and `GravityTide` against exact pull differences.
## Stars

A star is a world on a closed-form orbit whose light every world it reaches
derives (`WorldRenderLightSource`, `FixedConicOrbit`); its outpost, dangers and
the ship's seam to it stand. What is left, in the order it matters:

1. **The light derived per view.** The sourced light is placed once per world a
   frame from the frame's first view, so a second view far from the first is lit
   and shadowed from the first's direction. It needs a light record per view
   (each view's light mask selecting its own) and a light direction per shadow
   anchor (`SdfWorldShadows`), since a world's cascades are drawn once for every
   view. *Check:* two seats on either side of the star at the pass are each lit
   from the star.
2. **Indirect light beside a star.** The irradiance volume's shared-exponent
   cubes top out near 65,000 nits, so bounce light beside the star saturates;
   the direct light, stored at the view's scale, does not.
3. **A moving seam.** A star-centred system, where planets orbit, needs an
   adjacency whose frame relation rides a clock; `WorldFrameIsometry` is fixed.
   The debug system avoids it by letting the star circle the planet.
4. **The planet from the star.** A sky view's draw distance is capped below the
   15 km between the star and the valley, so the outpost's sky shows no planet.

The valley's sun dimming with the switch is item 2 of the physics list above.

## Simulation follows attention

Attention-driven simulation runs through `WorldAttention`, `WorldTick.Lapse`, `WorldMachineAttention` and `WorldAutonomyFar` ([decision](../decisions/worlds-and-federation.md#simulation-follows-attention)). Each step below names the check that shows it worked:

1. **Worlds joined by an adjacency lapse together.** The moon and the debug
   world share the `sky` seam, so neither lapses as an instance; lapse the pair
   as one unit when both stand below their bars. *Check:* `world.rate` on the
   moon reads lapsed ticks while nobody stands near either side of the seam, and
   the seam's round trip still reproduces.
2. **A lapsed body coasts by its producer's law.** A curve follower's station
   has an exact closed form (`WorldPopulation`'s `AdvanceCurveArc`); a navigated
   body needs its route's arc advanced by speed and time. The law is an authored
   member of the producer program, standing still the neutral default.
   *Check:* a curve follower's station after a lapse equals its station when
   stepped throughout.
3. **A remote observer's attention arrives with its session.** An observer in
   another process always counts as watching; carry the observing surface's
   reading on the federation observation. *Check:* a remote observer far from
   its surface leaves the destination lapsing.
4. **Rule evaluation skips what it can prove.** A lapse is exact for values
   that are a law of time and holds everything else; each subsystem that can
   name its next event narrows what an author accepts (the deadline tables can
   today; a rule's gate can once bounded over an interval of ticks). *Check:* a
   world whose only activity is deadlines steps only at those ticks and matches
   one stepped throughout.
5. **An observer in another world attends a machine.** A machine's attention
   reads only its own world, so a player looking into the hall through a
   painting sees its decks stand still. The observing surface's reading
   (`WorldObservationSession.Attention`) is the observing world's fact: the host
   notes each change on the observed row's tape, as it notes a lapse, and the
   tick counts a watched session's arrival frame as a place someone stands.
   *Check:* in a two-world scenario a machine beside an arrival frame runs while
   the seat stands by the window onto it, stands suspended when the seat is far,
   and reproduces. A pair of doors within one world needs no tape: a body within
   reach of one door counts as standing at its counterpart, with the reach it
   has left.

---

[Plans](README.md) · [Valley and moons](valley-and-moons.md) · [Portals in play](portals-in-play.md) · [Decisions](../decisions/worlds-and-federation.md)
