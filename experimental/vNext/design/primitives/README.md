# Primitives

The pieces of std that collision and physics are built from, one at a time. Each section says what the piece does, what
it decides, how it is checked, and where the language or the compiler got in the way.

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

A cylinder comes next. Its nearest point needs a square root, so it cannot be exact in the same way.

### Where the language got in the way

Each line names the code that showed it.

- The checker does not know that `|n % d| < d` or `|n / d| <= |n|`. A quotient moved by one toward the nearest needs
  `wrap` or a range on `n`: `return if a < 0 then wrap(q - 1) else wrap(q + 1)` in `Wholes.nearest_divide`.
- A fixed-point formula cannot divide exactly by a variable, for the divisor rounds first. Every exact solve drops to raw
  `i128`: `from_raw(sat(i64(Wholes.nearest_divide(a = i128(a.from) * d + i128(a.by) * n, b = d))))`. The `sat` never
  holds, but nothing says so.
- `x * x` may be negative to the checker: `i128(a.by) * i128(a.by)` needed `i128(abs(a.by)) * i128(abs(a.by))` to fit
  `0..=1 << 74`.
- Taking members apart loses a range's lower end: after `let (p, q) = (at.p, at.q)`, `q` was `0..=2^37` though
  `Share.q` is `1..=2^37`.
- A condition does not carry to a later line. `det > 0` is known where `s_top` is not 0, but the return needs
  `max(det, 1)`. `if nx { px += 1 }`, where `nx` holds only below 2, needs `min(px + 1, 2)`.
- An `every` cannot narrow its types, and an exact-width sentence over `i128` does not fit: `(a - q * b) * 2 <= b` is
  refused for `T = i128`. The sentence of `nearest_divide` goes through `floor_modulo` instead.
- `every` takes 400 even draws, with no way to ask for more cases or for the rare ones (see above).
- `raw` takes lanes, `from_raw` does not: `from_raw((x.from, y.from, z.from))` is refused.
- A decimal of more than 9 places is refused in an example's comparison, `try(a = 1, b = 3) == 0.111114501953125`, but
  taken as an argument, `b = (1.0000152587890625, 1, 0)`.
- A private function's name takes the name from every local in its module. Adding `fn ends` broke `let ends` in
  the sentence of `crossed`, and a sentence's `let slope` clashed with `fn slope`.
- `puckc` has no way to show the machine code of one function, so I could not see why a walk along the faces cost
  twice the bracket, 100.9 ns against 24.6 ns usual, though it does less arithmetic.
