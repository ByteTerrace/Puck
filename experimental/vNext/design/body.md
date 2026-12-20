# Walking and jumping

Start with a box or a flat-footed capsule against boxes so a stair needs
only a step height. Use the same solids for motion and drawing. Find
contacts once per tick. Slide the full step along the ground or refuse it
without changing state. Turn the stick into world coordinates at the camera
before sending it.

## Movement defaults

| | |
|---|---|
| Walk | 4 m/s (5 for the default avatar), run × 2; starts at 40 m/s², stops at 50; backward × 0.7, sideways × 0.85 while the facing is held |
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

## Keep jump height independent of tick rate

For each interval of constant acceleration, use the speed at its start.

```text
place += v * dt + a * dt * dt / 2
v     += a * dt
```

Split the tick at the apex, after `v / rise` seconds. Use falling gravity
for the remainder. This gives a jump height of `v² / (2 · rise)`.
Likewise, after `(target - v) / engage` seconds at constant acceleration,
coast at the target speed. Close `1 - exp2(-dt / half_life)` of the
remaining turn per step.

Use the world's rate for `dt`. To time a buffered jump or a late press
within a tick, carry the press time in the input.
