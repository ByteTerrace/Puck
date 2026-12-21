# Primitives

The pieces of std that collision and physics are built from, one at a time. Each section says what the piece does, what
it decides, how it is checked, and where the language or the compiler got in the way.

Each piece reads the old engine's version and its rulings first, is written as std would want it, over lanes where it
fits, with an `every` sentence, and is timed on the Steam Deck against the best known code. No world uses them yet.

| Piece | Share of the gallery's tick | State |
|---|---|---|
| 1. Closest points: box, capsule, cylinder | about 25 % | box and segment done; cylinder open |
| 2. Sliced sweeps by conservative advancement, `Boxes.crossed3` as the pre-test | | |
| 3. A sorted-sweep broad phase: X sorted, a Y/Z hash grid, small nearly sorted sorts | | |
| 4. GJK and EPA, with fixed `log2` and `exp2` for superellipsoid supports | | |
| 5. The 15-axis box-box test | | |
| 6. Inertia: a symmetric 3x3 inverse, the parallel axis, the gyroscopic step | | |
| 7. Sequential impulses with islands (a union-find) | | |
| 8. XPBD nets | | |

Catmull-Rom, smoothstep, `pdep` and `pext` come when a caller does. `pdep` and `pext` are microcode on Zen 2, so a
software form is timed first. The shares are guesses from the gallery's reading.

## 1. Closest points

[`Boxes.nearest`](../../src/std/boxes.puck) clamps a point into a box over 2 or 3 lanes.
[`Segments.nearest_box`](../../src/std/segments.puck) finds where a segment comes nearest a box in the box's frame, and
[`Segments.nearest`](../../src/std/segments.puck) where two segments come nearest each other. A capsule is a segment and a
radius, so these two answer capsule against box and capsule against capsule. Both return the segment's point and the
gap to it from the other's point.

- **Exact.** Every intermediate is an integer of at most 128 bits, and each lane of the answer is rounded once, to the
  nearest step, halves to even. The ranges in the signatures keep it so: 2^20 m about the box and 2^21 m along for
  `nearest_box`, 128 m for `nearest`, whose solve has products of degree five. Callers pass shapes in a frame near them.
- **Against a box, no edge solves.** The old engine tried both ends against the box and the segment against the 12
  edges. Half the slope of the squared distance, `h(t)`, never falls along the segment and is linear between the places
  where the segment crosses a face. `nearest_box` finds the first share where `h` is not below zero. It decides `h`'s
  sign exactly at the two ends and at most six crossings. Between the last crossing below zero and the first above it,
  the root of a single line gives the answer. When the nearest point is an end, two signs settle it. These are most
  capsule cases: 24.6 ns usual on the Steam Deck by `puckc prices`, 405 ns at the longest.
- **Against a segment, Ericson's clamped solve**, as the old engine's `ClosestDelta` does it, without the
  `BigInteger` fallback. 147 ns usual, 229 ns at the longest.
- **Where many points are as near**, as along a face or between parallel segments, the answer is the one nearest the
  segment's start.

Each function has a sentence over many cases:

- The point lies on the segment, within rounding.
- The slope of the squared distance is zero there, or leads away at an end, within rounding. The squared distance is
  convex, so this proves the point nearest.
- No sampled point is nearer.
- Mirrored or turned, the answer mirrors or turns with it. This judges each face on the cases of every face.

Planted mistakes, each caught: any one of the six faces dropped, the slope's sign taken at zero, an axis's side lost,
the rounding moved by half a step, the order of two crossings reversed, a face's sign flipped, the clamp's bounds
swapped, and in the segment solve a clamp not solved again, a wrong share at either end, a lost term in the gap, and a
sign in the share. One plant passes: a share one part in 2^40 off, which no rounded answer shows.

Dropping one face got past 400 cases over 1,000 m, and two of the six faces got past them over a few metres. The
sentence on the slope's sign and the one on symmetry caught them all. Two examples keep the cases that showed it.

### The cylinder, not started

The old engine's `FixedCylinderContact` takes a point against the profile, with a chamfer and a radius, and a tilted
capsule by a bounded line search. The plan:

- The solid cylinder about the y axis, radius `r` and half height `h`, is a disk times an interval, so its nearest
  point to a point is the nearest of each: `y` clamped, and `(x, z)` scaled by `r / |(x, z)|` where it lies outside the
  disk. A rounded cylinder is the core cylinder and a radius, as a capsule is a segment and a radius.
- Rounded once without a square root's error: take an estimate `k` of `x r / |(x, z)|`, then fix it by exact integer
  comparisons of `(2k +- 1)^2 (x^2 + z^2)` with `4 x^2 r^2`. In a declared range of about 2^10 m every product fits
  `i128`.
- A segment against it: the squared distance is convex along the segment, and the sign of its slope at a share can be
  decided exactly, by comparing squares in the same way. A bisection on that sign, bounded by the bits of a share,
  finds the point. Whether the answer can be the exact point rounded once, or only within a step, is to be found.
- Its sentence as the box's: on the segment, the slope zero or leading away, mirrored and turned answers matching.

### Where the language got in the way

Each line names the code that showed it.

- For signed division, the checker does not track the relation `|n % d| < d` or that a nonzero remainder forces
  `d >= 2` (so `|n / d| < |n|`). Moving a quotient by one toward the nearest integer therefore needs `wrap` or a
  narrower range on `n`: `return if a < 0 then wrap(q - 1) else wrap(q + 1)` in `Wholes.nearest_divide`.
- A fixed-point formula cannot divide exactly by a variable, for the divisor rounds first. Every exact solve drops to raw
  `i128`: `from_raw(sat(i64(Wholes.nearest_divide(a = i128(a.from) * d + i128(a.by) * n, b = d))))`. The `sat` never
  clamps, but nothing proves it.
- Only a bare name's square `x * x` is proved nonnegative, not a converted expression: `i128(a.by) * i128(a.by)`
  needed `i128(abs(a.by)) * i128(abs(a.by))` to fit `0..=1 << 74`.
- Packing members into a vector to unpack them joins their ranges across lanes: after `let (p, q) = (at.p, at.q)`,
  `q` was `0..=2^37` though `Share.q` is `1..=2^37`.
- Facts implied by an earlier value do not carry across lines. `det > 0` is known where `s_top` is not 0, but the
  return needs `max(det, 1)`. `if nx { px += 1 }`, where `nx` holds only below 2, needs `min(px + 1, 2)`.
- An `every` cannot narrow its types, and an exact-width sentence over `i128` does not fit: `(a - q * b) * 2 <= b` is
  refused for `T = i128`. The sentence of `nearest_divide` goes through `floor_modulo` instead.
- `every` takes 400 even draws, with no way to ask for more cases or for the rare ones (see above).
- Neither `raw` nor `from_raw` takes vectors: `raw(half)` and `from_raw((x.from, y.from, z.from))` are both refused,
  so callers convert lane by lane.
- A decimal of more than 9 places is refused in an example's comparison, `try(a = 1, b = 3) == 0.111114501953125`, but
  taken as an argument, `b = (1.0000152587890625, 1, 0)`.
- A private function's name takes the name from every local in its module. Adding `fn ends` broke `let ends` in
  the sentence of `crossed`, and a sentence's `let slope` clashed with `fn slope`.
- `puckc` has no command to show the machine code of one function, so it is not clear why a walk along the faces cost
  twice the bracket (100.9 ns against 24.6 ns usual) despite doing less arithmetic.
