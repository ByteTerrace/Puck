# A walking body: what comes over, what does not

Read from the old engine's [actions](../../../worlds/standard/player/actions.puck), [player](../../../worlds/standard/player/player.puck),
[kits](../../../worlds/standard/kits.puck), [motion](../../../worlds/standard/motion.puck), `src/Puck.Physics` and
`src/Puck.World.Server/WorldBody*.cs`. No old world was run for it.

## Keep: the figures

| | |
|---|---|
| Walk | 4 m/s (default avatar 5), run × 2; starts at 40 m/s², stops at 50; backward × 0.7, sideways × 0.85 while the facing is held |
| Turn | half-life 0.035 s, at once below 0.5 m/s; past 100° above 2.5 m/s: skid 0.1 s, then spin 0.1 s |
| Capsule | 1.68 m high, radius 0.25; in a suit 2.06 and 0.35 |
| Ground | step 0.3 m, snap 0.3 m, slopes to 60°, skin 0.02 m |
| Gravity | falling 46 m/s², rising 28; a world of 18 scales the rise to 10.96 |
| Jump | 3.7 m/s; letting go keeps 0.45 of the rise; suits 5.1 and 6 |
| Platformer | run 7.5 to 8, jump 16.5 to 18, fall 70 to 80, rise 46 to 50, sink 22 to 24; starts at 110 to 120, stops at 150 to 160 |
| Forgiveness | jump buffer 0.1 s, coyote time 0.1 s |
| Wall | slide 3 m/s; jump 17 up and 10 away, 0.15 s |
| Climb | 2.2 m/s on 60° to 120°, after pushing for 0.2 s; leap 9 m/s; let go, no regrab for 0.4 s |
| Stamina | 10; moving costs 1 a second, hanging nothing, a leap 2; 3 a second come back on the ground; empty means winded until full |
| Others | dash 14 m/s for 0.2 s, again after 0.8; glide 2.5; swim 2.5; jetpack 10; mantle 1.5 m in 0.3 s; drop through 0.2 s |

Buffer and coyote time are 0 unless a kit sets them, and the default avatar does not. Make 0.1 s the default.

Keep these rules too: the camera turns the stick into a direction in the world before it is sent; a step slides along the ground at its full
length; what the body touches is found once a tick; a refused step changes nothing.

## Leave: what was wrong or dear

- **The jump's height depended on the tick rate.** Speed changed first and then moved the body for the whole tick, which loses `v·dt/2`. A jump of
  3.7 m/s under 10.96 m/s² should rise 0.625 m. Reckoned, not run, it is 0.563 at 30 Hz and 0.594 at 60.
- **Actions were data for an interpreter**: 27 operations, two almost equal switch tables, facts and registers found by name. Without an `else` or
  a state, the jetpack, dropping and being winded each needed doubled triggers.
- **A capsule's round foot met the edges of stairs.** One step could take a sweep, a step-up of four more and a support query, a snap, an edge rule and
  a walk over folds, and the drawn body then needed a line of its own to look right.
- **Solids were distance fields.** An advance took 4.4 solves of 73 samples; half went into the snap, until a ray took its place.
- **Turning at a fixed speed** made the body waggle. The half-life above cured it.

## The formulas for any rate

Between two ticks the acceleration is constant, so step it exactly, as [Springs](../src/std/springs.puck) does:

```text
place += v * dt + a * dt * dt / 2
v     += a * dt
```

Where `a` changes inside a tick, split the tick there. At the top of a jump that is after `v / rise` seconds; the rest of the tick falls with
`fall`. Speeding up towards `target` ends after `(target - v) / engage`; the rest of the tick goes at `target`. The turn closes the share
`1 - exp2(-dt / half_life)` of its angle. A jump then rises `v² / (2 · rise)` at every rate. Only the moment of a press still falls on a tick.

## What the language needs first

1. **A view of a constant table of structs.** A body's figures can be a constant and a room's solids a table of `Boxes.Box3`, but `room[..]` is
   refused (`T011`), so a step that takes its solids as a view cannot be given a constant room.
2. **More than one stick of input** (`T009`): a second stick or a camera's direction, buttons with names, triggers by degree. Without the time of
   a press inside its tick, buffer and coyote time are whole ticks.
3. **The world's rate inside a tick.** Today `hz = 60` is written beside `rate 60`, and seconds are turned into ticks by hand.
4. **Solids written once** for the tick and the picture.

The rest is there: an enum with `match` for what the body is doing, structs in and out of `step`, a view of `Boxes.Box3` for the solids. Start
with a box or a flat-footed capsule against boxes, so that stairs need only the step height.

The first two refusals were tried at cf260a4f08.
