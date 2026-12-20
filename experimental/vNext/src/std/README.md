# Standard modules

From `experimental/vNext`, run `puckc reference src/std` for signatures and examples.
Use `puckc ask Vectors.unit` to find callers. Supply the modules a world imports
when building it, including their imports.

```text
puckc compose worlds/marks src/std/bits.puck src/std/chance.puck --out out/marks
```

- [Cells](../../worlds/cells/cells.puck) orders spatial keys with [Zorder](zorder.puck)
  and sorts them with their object numbers using [Sorts](sorts.puck).
- [Moon](../../worlds/moon/moon.puck) integrates per-second rates.
- [Court](../../worlds/court/court.puck) tests moving bodies against boxes.
- [Stroll](../../worlds/stroll/stroll.puck) follows a target with a damped spring.

In a shader, the same names in `Angles`, `Vectors`, `Rotations`, `Headings` and `Noise` take and give `float32`, rounded by each device.

Keep these modules independent of the host and OS. Use [P384](p384.puck) only
for public data. Its operations take variable time.
