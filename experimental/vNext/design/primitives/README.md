# Primitives

The pieces of std that collision and physics are built from, one at a time. Each section says what the piece does, what
it decides, how it is checked, and where the language or the compiler got in the way.

Each piece reads the old engine's version and its rulings first, is written as std would want it, over lanes where it
fits, with an `every` sentence, and is timed on the Steam Deck against the best known code. No world uses them yet.

| Piece | Share of the gallery's tick | State |
|---|---|---|
| 1. Closest points: box, capsule, cylinder | about 25 % | box, segment and cylinder done, and a point inside each |
| 2. Sliced sweeps by conservative advancement, `Boxes.crossed3` as the pre-test | | a capsule or sphere against a box, cylinder or capsule; a core's way out of a box |
| 3. A sorted-sweep broad phase: X sorted, a Y/Z hash grid, small nearly sorted sorts | | pairs and a box's balls over a sorted grid, built again from the last order |
| 4. GJK and EPA, with fixed `log2` and `exp2` for superellipsoid supports | | `log2`, `exp2` and powers; supports; GJK and EPA, with a certificate sentence |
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

### The cylinder

[`Cylinders.nearest`](../../src/std/cylinders.puck) finds the point of a solid cylinder about the y axis nearest a
point, and [`Segments.nearest_cylinder`](../../src/std/segments.puck) where a segment comes nearest one. A capsule is a
segment and a radius, and a rounded cylinder is its core and a radius, so these two answer sphere and capsule against
either. The old engine's `FixedCylinderContact` also cuts the rims with a chamfer; none of the gallery's cylinders has
one yet, and nothing here does.

- **A point, rounded once.** The cylinder is a disk times an interval, so `y` is clamped and `(x, z)`, where it lies
  outside the disk, is carried onto the circle: each lane is `x r / sqrt(x^2 + z^2)`. Twice that lies from `m` to below
  `m + 1`, where `m` is the whole root of `4 x^2 r^2` divided by `x^2 + z^2`, floored. The lane rounds to
  `(m + 1) / 2`: it is never a half, for then `(x, z)` and its length would be a Pythagorean triple whose hypotenuse
  has more factors of 2 than a leg, and none has. Every product fits 128 bits within 2^14 m.
- **A segment, by the half steps of its lanes.** Half the slope of the squared distance along the segment is
  `h = (1 - r / |(x, z)|) (x bx + z bz) + e by` outside the circle and `e by` within it, where `e` is how far `y` lies
  outside the slab. It never falls, for the squared distance from a convex solid is convex, and its sign at a share
  `p / q` is decided exactly: times `q |(x, z)|` it is `sqrt(S) a - c` for whole numbers, and only where `a` and `c`
  are on the same side of zero does it need `S a^2` against `c^2`. Where the segment passes the rim the nearest share
  is the root of a quartic, so there is no closed form to round. Instead the sign of `h` at a lane's half step, the
  share where that lane is `k + 1/2`, says on which side of it the nearest share lies, so a binary search over those
  shares rounds the lane once. The lane that moves most is searched first, about 25 signs at 128 m. Within half a step
  of its answer the other lanes move at most a step, so each has two or three steps left: one or two signs each.
- **So the answer is the exact point rounded once, not only within a step**, and halves go to the even step. Halves
  happen: a slanting segment past the rim comes nearest the axis on a half step when its lanes differ by an odd number
  of steps. Where the slope is zero at a half step the nearest share is that one, unless the squared distance was
  already level just before: in the solid, beside the wall on a way along the axis, or over a cap on a way across it.
- **Exact width stops at 128 bits.** At 128 m, `S a^2` and `c^2` take up to 243 bits. `beyond_root` compares them
  from four `mul_wide` products a side, in one function with its own sentence, so a wider language can replace it.
  Most signs need it, for `a` and `c` are mostly on one side. Prices are for the desktop.

Its sentences: the point lies on the segment within rounding, the slope is zero there or leads away at an end, no
sampled point is nearer, a sampled point that meets the cylinder means no gap, and of sampled points as near, none comes
before the answer. Mirrored through the centre, mirrored in y, or turned a quarter about the axis, the answer does
likewise, exactly. For the point, each lane is checked as rounded once by its own inequalities, `(2k - 1)^2 S` and
`(2k + 1)^2 S` about `4 x^2 r^2`. `product` and `beyond_root` each have a sentence: against direct 128-bit arithmetic
where it fits, and at full width about whole roots, where one more or one less settles the sign.

Planted mistakes, each caught, 31: for the point, rounding down, a half step up, a lost sign, the z lane from x, y not
clamped, or clamped above only, a disk 8 steps too wide, and the root of the wrong quotient. For the segment, a half to
the odd step, never or always level, either of the level ways along the axis or over a cap missing, the slab's or the
circle's edge read the wrong way, the rim term's sign, the y term lost, the slab clamped at 0, the end taken where the
slope is zero there, zero slope read as before, the half step below for above, an off search, a window a step narrow,
no ceiling, the lead's sign ignored, y never leading or x leading when it moves less, and in the wide compare a lost
carry in either half, the low halves compared reversed, and a square's high half dropped. Six plants pass, and none is
a mistake: two guards and a still lane that the search never reaches, the circle tested strictly, where on the circle
the rim's form gives `e by` as well, a start with zero slope, which the search finds anyway, and for the point a disk
wider by less than half a step, whose points round back onto themselves.

Three of them passed 400 cases at first: the way along the axis, and both edges read the wrong way. A way along the
axis or flat across it does not come by chance, so the sentence takes `upright` and `flat` to ask for them, and two
examples enter the solid where another lane is a half.

### Inside

`nearest` answers distance, and inside a solid the distance is zero, so it gives gap 0 there and no way out. The old
engine's box path and `FixedCylinderContact` answer inside with a signed depth and the face's normal, and `TryPush`
pushes along it. Sweeps start from a body that may already overlap after rounding, so each shape has an inside answer
beside `nearest`, a [`Boxes.Exit`](../../src/std/boxes.puck): the depth to go and the outward normal, none when outside.

- [`Boxes.inside`](../../src/std/boxes.puck) leaves through the nearest face, as the old `BoxInteriorExit` does: of
  faces as near, x before y before z, and on one axis the greater face. Its sentence: pushed by the depth along the
  normal, the point lies on that face; the depth along any of the six ways stays within, and a step more along the
  normal leaves; faces before it in the order are strictly farther. It is written for three lanes (see below).
- [`Cylinders.inside`](../../src/std/cylinders.puck) leaves through the wall or the nearer cap. A cap as near as the
  wall comes first, and at the middle the upper one, as the old engine has it; on the axis the wall's way is x. The
  choice is exact, `|(x, z)| <= r - cap` in whole numbers, and the depth and each lane of the normal are rounded once:
  the depth is the radius less a root rounded once, and the normal's lanes are `onto` with a radius of one.
- Outside is exact, `x^2 + z^2 > r^2`. Within half a step outside the wall, `nearest` rounds a point back onto
  itself, so it cannot tell, and the sentence states it in whole numbers.

Planted mistakes, each caught, 21: for the box, x's or y's ties lost, z never taken, the normal's sign flipped, the
lesser face winning a tie, a depth from one face only or from the wrong axis, an outside point answered, the depth a
step short, and the z normal put on y; for the cylinder, outside within a step or in y answered, the wall winning a
tie, the cap's sign lost, the middle to the lower cap, the cap's test without its sign, the axis's way along z, the
depth a step short, the normal's lanes swapped or inward, and its rounding down. One plant, y before z on a tie, passed
the sentence until it said that earlier faces are strictly farther. Two examples keep the ties along x and between y
and z.

A capsule's core that meets a box or a cylinder needs more than a point. The box's way out comes with sweeps, which meet
it first; the cylinder's is still open.

## 2. Sweeps

[`Sweeps.sweep`](../../src/std/sweeps.puck) moves a capsule along a straight move, or a sphere where its core is zero,
against a box, a cylinder or another capsule in the solid's own frame. It answers how much of the move the body makes
before it may touch: a share of the move, why it stopped (clear, in contact, or the budget spent), and how many gaps it
measured. Every share up to the answer is clear, however fast the move and however thin the solid. The one exception is
a body that starts within the solid, which answers contact at 0.

- **The boxes first.** The old analytic solver crossed the slices no collider's box could reach
  (`FixedAabb.ClearFraction`). The old field sweep advanced by a clearance and proved each step with a bounds query.
  Here, the body's box moving through the solid's is one point moving through the solid's box grown by the body's size,
  so [`Boxes.crossed3`](../../src/std/boxes.puck) answers it exactly. Where the boxes never meet, the move is clear
  without a step. Otherwise the sweep starts where they first meet, and is clear a step past where they part.
- **Then steps by exact distance.** Each step measures the gap with the closest points of piece 1: `nearest_box`,
  `nearest_cylinder` or `nearest`. It takes off both radii and 3 raw steps for rounding, half a step a lane in the
  body's place and in each of the gap's two points. Then it moves on by what is left, over the move's length rounded up.
  The distance between two solids changes no faster than one of them moves, so a step needs no proof of its own. The
  old field sweep needed one, because its field's Lipschitz bound was not exact.
- **Where it stops.** In contact once what is left is the tolerance or less, and spent after the budget. A smaller
  budget sweeps a prefix of a larger one, as in the old sweep. Shares lie on the 2^-62 grid of `unit64` and round
  down.
- **Slices.** The gallery sweeps each slice of a move, no longer than half the body's radius. Here, with the boxes as
  the pre-test and steps by exact distance, a move needs no slices to stay out of a thin wall. A caller that solves
  contact slice by slice reads from the share how many whole slices are clear.
- **Running beside a solid is the slow case.** A sphere passing over a box's edge, within the boxes but never touching,
  takes more than 20 steps along the top (the example `edge`). The budget bounds this.
- **A core within a box.** A capsule that starts within a box needs a way out, and a point's way out is not enough.
  [`Segments.inside_box`](../../src/std/segments.puck) takes the least depth over six axes, as the old
  `InteriorSegmentPush` does. These are the three faces' axes and the three across the segment and an edge, which
  together separate any segment from any box. A depth below zero on any of them is a miss, and the least depth is the
  exact way to touching. Depths compare exactly, `n1^2 s2` against `n2^2 s1`, up to 2^145 through the 256-bit
  `product`. The depth across is rounded once and never falls on a half step: over the gcd of its two lanes, the
  axis's length is the odd hypotenuse of a primitive triple. Each lane of the normal is `Cylinders.onto` with a radius
  of one, so `onto` is now exported. Faces come before the axes across, each in the order x, y, z. On one axis the
  segment leaves on the side it lies on. Where it lies on the middle, it takes the side whose first nonzero lane is
  positive. The old engine took the axis's own sign there, which turns with the segment's direction.

The sweep's sentence holds at a drawn share up to the answer, in four ways:

- by the solid's distance to the core;
- by each solid's answer for a point, at a drawn point of the core and at both ends of it at the answer;
- for a sphere against a box, exactly: the true centre at a share on a grid of 2^-30, against the radius;
- in contact, the body is within the tolerance, and a larger budget goes on from where a smaller one stopped.

The sentence of `inside_box`:

- a still segment leaves as `Boxes.inside` has it;
- it misses exactly when `crossed3` misses;
- the normal is a unit vector, along an axis or square to the segment;
- the depth and a little more along the normal clears the box by `crossed3`, and a little less along the normal or
  along any drawn way does not;
- run backwards, the segment leaves the same way, and mirrored, it is as deep.

Planted mistakes in `inside_box`, all 20 caught, three of them by the range checker, whose proofs break where a miss
goes unseen:

- a face's or an axis's miss lost, or a face or an axis across that never wins;
- ties to the later way, the comparison reversed, a face's depth from the start alone, the greater face flipped;
- an extent's lane lost or the lanes swapped, the projection's sign, the outward side flipped, the tie at the middle
  taken by direction;
- the depth rounded down, the normal's lanes swapped or on the wrong axis, the sign of the axis across y, its normal's
  sign, and its test for nothing.

The tie to the later way and the tie at the middle passed until there were examples. A plant of the depth's halves to
even could not be caught, and showed that no half step arises, so that branch is gone.

Planted mistakes in `sweep`, 22, of which 20 are caught:

- the rounding slack dropped, or a step doubled;
- the body's radius ignored, or the capsule's;
- the exit taken at the entry;
- the body's box without its radius or from its start alone, the solid's box not grown, a cylinder's box too narrow,
  a capsule's box without its radius or from one end;
- contact strictly below the tolerance, never contact, the step count off, spent answered as clear;
- every step measured from the start, the core dropped from the box's distance, a lane of the gap or of the move lost;
- the budget off by one.

Three of them passed at first. The dropped slack was caught once the sentence worked a sphere against a box exactly.
The dropped core was caught once the core's ends were measured as points. Contact strictly below the tolerance was
caught by the example along an edge.

Two plants pass. One rounds the move's length down; the other takes the exit at the rounded-down share rather than one
step of 2^-62 past it. Each moves the answer by less than a raw step, which the slack of 3 covers.

Not timed: this machine does no timing. The `usual` blocks model the gallery's visitor capsule, so `puckc prices` can
price both functions.

## 3. Broad phase

[`Crowds`](../../src/std/crowds.puck) finds which bounding balls of a crowd may touch, and which may meet a box, as the
old `FixedSweepGrid` does. `build` sorts the balls along x by their least x and then slot, and sorts them again into a
grid over y and z. `pairs` and `query` answer from those two orders. Every answer is a function of the balls alone.

- **A sorted grid, not a hash.** The old grid kept its cells in a `Dictionary` keyed by cell. Here a cell's key is
  exact: its y coordinate above its z, each in 32 bits. The grid is the sweep's ordinals sorted by that key with
  `Sorts.by_key`, so a cell is a run found by binary search, and each run is in sweep order because the sort is stable.
  No two cells share a key, and the cells come in a fixed order.
- **The sweep key carries the slot.** A key is the least x, moved up by 2^37 raw steps, above a 24-bit slot. Keys are
  distinct, their order is the sweep's, and a slot comes back from its low bits, so no separate list of slots is kept.
  Centres and radii lie within 2^20 m, and a crowd holds up to 2^24 balls.
- **Built again.** The caller keeps the keys from the last tick. Building `again` takes the balls in that order, so
  the keys are nearly sorted where the balls moved little, and `Sorts.by_key` sorts them by insertion. A slot held twice
  gives the same key twice, side by side once sorted, so `build` refuses it.
- **Pairs.** A cell is at least twice the largest radius wide, so two balls whose boxes meet have centres in the same
  or neighbouring cells. For each ball in sweep order, `pairs` merges the later members of the nine cells about it by
  sweep order, and stops where their least x passes its greatest x. Two balls that both rest are skipped, as the old
  `activeOnly` search does. A pair whose boxes do not meet costs no budget, as in the old grid. Where the budget runs
  out with a candidate still in reach, the answer says `limited`; where the view for pairs runs out, `full`.
- **A box's balls.** `query` grows the box by the largest radius and looks at the cells under it. Where there are more
  of those cells than balls, it walks all the balls in the grid's order, which gives the same answer. Within a cell,
  a binary search skips the balls whose least x lies more than two of the largest radii before the box, as the old
  partition point does.

The sentence draws up to 40 balls, centred within 0.25 to 16 m of the origin and up to 2 m round, one in four at
rest, and holds:

- the sweep holds each slot once, in order of least x and then slot;
- the grid holds each ordinal under its ball's cell, in order of cell and then sweep;
- the pairs are exactly those of one ball at a time over all later balls in sweep order, with the same budget and
  `limited`, and with budget to spare, as many as all the pairs whose boxes meet;
- a drawn box's balls are exactly those whose boxes meet it, in the grid's order;
- built again from the sweep reversed, the image is the same.

A second sentence holds that a cell is the floor of a lane over the width, below zero too. The example adds a face
shared at x = 1, a budget of one, too little room for the pairs, and an order that holds a slot twice.

Planted mistakes, all 23 caught:

- a row or a column of the nine cells lost, the y and z of the grid swapped, cells one radius wide;
- the merge stopping a step early, reaching one radius, taking the ball itself, or skipping a candidate;
- a pair skipped where one ball rests, no cull, the budget one over, `limited` never said;
- cells rounded toward zero, the slot left out of the key, a slot held twice let through, the last order ignored, a
  lower bound searched as an upper;
- the query reaching back one radius, stopping a step early, its cells not grown, either way of walking without the
  cull, and always walking by cells.

Three passed at first. The merge stopping a step early and the query stopping a step early were caught once the
example had a face shared exactly at x = 1, and a query box touching a ball by its face. Cells rounded toward zero were
caught by the sentence of `cell`. Always walking by cells is caught only by the step limit: an empty crowd and a wide
box walk 2^24 cells a lane.

Not timed: this machine does no timing. The `usual` blocks model a body and the colliders near it in the gallery, 32
within 4 m and up to 0.7 m round, so `puckc prices` can price building again and finding the pairs.

## 4. GJK and EPA

### Powers

A superellipsoid's support takes each lane's weight to a fractional power. [`Powers`](../../src/std/powers.puck)
gives `log2` and `exp2` for that, and `power`, a share to a power from 0 to 64. The old engine has `FixedQ4816.Log2`,
`Exp2` and `Pow` on the Q16 grid. Those use a 128-interval table and a polynomial, work at 56 to 62 fraction bits
inside, and have exact paths for whole powers.

- **On shares, at 2^-56.** A superellipsoid's weights and their powers lie from 0 to 1, so here every value is a share
  on the 2^-62 grid. A logarithm is an `i64` in steps of 2^-56, from -62 to 0. A power then carries a relative error
  of `(p + 2) 2^-56` and a step. On the Q16 grid, a log good to 2^-16 moves a 1 m support by a raw step.
- **Plain, with no constants.** `log2` squares the mantissa once for each bit of the answer, 57 times, and rounds
  the last bit away. Errors made at step k shrink by 2^-k, so the answer is within about half a step. `exp2` multiplies
  together one root of one half, 2^(-2^-j), for each bit of the fraction, on the 2^-63 grid. The roots come from
  repeated square roots of one half, worked out when the module is compiled, each rounded to nearest. There are no
  magic numbers to get wrong. This is the plain version. The fast version, a table and a polynomial as in the old
  engine, comes once the desktop has timed it.
- **One true tie.** 2 to a whole power is exact, and 2^-63 is half a step: it ties to 0, the even neighbour, as the
  old `Exp2` ties 2^-17. No other power of two lands on a half step, for 2^y is irrational where y is not whole.
- `power` answers 1 at a power of 0, `x` itself at a power of 1, and 0 where the power falls below 2^-64.

The sentences:

- halving a share with its low bits clear moves its `log2` by exactly one, and squaring it doubles it within three
  steps;
- `exp2` is exact at whole powers, undoes `log2` within a relative 2^-55, and its square is the `exp2` of twice the
  power;
- each root is the nearest to the square root of the one before;
- at a power a/n, for n of 1, 2 or 4 and a up to 3, the answer to the power n against `x` to the power a, both exact in
  256 bits, is within the contract's slack;
- the power of a sum is the product of the powers.

Planted mistakes, 19, of which 17 are caught:

- the roots truncated, started from a third, or one fewer;
- the log's bits reversed, not rounded, its whole part off, its halving wrong, or the log of 1 not 0;
- exp2's fraction bit off by one, not rounded at the end, its tie to 1, its whole part taken twice;
- the power's exponent truncated, by half, the power of 0 or at 0 wrong, the underflow early.

Four of them the range checker catches. Truncated roots passed until the sentence on the roots. Two pass: the log's
squares truncated, and exp2's products truncated. Each moves an answer by under a step of 2^-62 a multiply, which the
contract's slack takes in.

Not timed: this machine does no timing. The `usual` block models the gallery's superellipsoids, of exponents 2, 3, 4
and 8, so `puckc prices` can price the plain `power`.

### Supports

[`Supports`](../../src/std/supports.puck) gives the farthest point of a core along a way: a point, a box, a rod along
y, a cylinder upright on y, or a superellipsoid swept along y. The old engine's `FixedConvexGeometry` gives the same
supports on the Q16 grid. A lane whose way is 0 answers the middle of that lane, so a box's support along an axis is
the middle of a face, not a corner. The superellipsoid's support takes each lane's weight `|t e|` to the power
`q = p / (p - 1)`. It works in logs from `Powers`, so the point is the exact one within a relative 2^-50 and a step.

The sentence: the support lies on the core and no point of it is farther along the way, against points drawn on the
core near and far; the support of the reverse way is the reverse point; mirroring x or z mirrors the point; and an
upright ellipse at exponent 2 meets an exact oracle, `Cylinders.onto`, within a step. Planted mistakes, 14, of which
13 are caught. The sum's quarter truncated passes: it moves the scale by a relative 2^-61.

### GJK and EPA

[`Contacts`](../../src/std/contacts.puck) gives `gap`: how far apart two solids are, or how deep they overlap, the way
between them and their nearest or deepest points. A solid is a core of `Supports` grown by a radius and placed by a
`Places.Place`. The old engine's `FixedConvexContact` pushes one body out of one collider, with a skin and a cap on its
steps.

- **Exact steering.** Places within 1024 m a lane and cores within 512 m keep every point of the difference of the
  cores within 2^28 raw steps. Every test that steers a search is then exact in `i128`: which vertex, edge or triangle
  of the simplex is nearest the origin (its shares as triple products, at most 2^118), whether a tetrahedron holds the
  origin, and which faces of the polytope a new point sees. Only the points are rounded, once a lane.
- **Cores first, radii after.** GJK meets the cores. Where they are apart, the radii come off their gap, so a rounded
  solid that overlaps within its radius needs no EPA. EPA runs only where the cores meet.
- **Finer than a step.** The nearest point of the simplex is kept 2^16 times finer than a raw step. On the raw grid,
  two segments a step apart gave a way off by 60 degrees; the sentence found it.
- **The least depth seen.** Each support EPA takes bounds the depth from above along its way. EPA answers the least of
  them, not the last. On a cylinder's curved side the last overshot by more than 16 steps; the sentence found it.

The sentence is a certificate, with no oracle: over two solids of each kind, turned and placed at random, the answer's
normal parts them by the answer within 16 steps, neither a drawn way nor one near the normal parts them by more, and
the nearest points stand apart along the normal by the answer within 8 steps. Examples: cubes apart and overlapping,
balls, and a rod within its radius of a cube.

Planted mistakes, 18, of which 14 are caught: the search turned toward `v`, its stop at once, no tetrahedron test,
a radius left out three ways, EPA stopping at once or keeping its last depth, the second solid not mirrored,
`sees` reversed, the horizon never cancelling, faces not wound, and a vertex or a triangle never nearest. Four
pass. The first way toward the offset, not away, and an edge that takes its own ends, change only the steps. A
flat tetrahedron held, and the origin on a face taken as outside, come only where four points of the difference
are coplanar or the cores touch to the step, which 400 draws do not meet. The last depth kept passed until the
cylinder case the sentence found joined the examples.

Where it stopped, and what is next:

- Built and holding: `Powers`, `Supports` and `Contacts` (`gap`), each with its sentence, examples and a gallery
  `usual`. Not timed: this machine does no timing.
- Next in piece 4: oracle sentences beside the certificate, `gap` of two boxes against `Boxes.nearest` and a segment
  against a box against `Segments.nearest_box`; a check that each nearest point lies on its solid; and the plants the
  certificate lets pass, in the list above.
- Then the fast versions, once the desktop has priced `gap`, and piece 5.

## Where the language got in the way

Each line names the code that showed it.

- A remainder other than zero gives a divisor at least 2 in size, and a `let` that cannot change is known again from its
  inputs where they are known better, so `Wholes.floor_divide` moves its quotient by one without `wrap`. In
  `Wholes.nearest_divide` the remainder is known nonzero only through `r >= b - r`, a fact of two terms the checker does
  not keep, so `return if a < 0 then wrap(q - 1) else wrap(q + 1)` keeps its wraps.
- A fixed-point formula cannot divide exactly by a variable, for the divisor rounds first. Every exact solve drops to raw
  `i128`: `from_raw(sat(i64(Wholes.nearest_divide(a = i128(a.from) * d + i128(a.by) * n, b = d))))`. The `sat` never
  clamps, but nothing proves it.
- Packing members into a vector to unpack them joins their ranges across lanes: after `let (p, q) = (at.p, at.q)`,
  `q` was `0..=2^37` though `Share.q` is `1..=2^37`.
- Facts that tie two values do not carry across lines. `det > 0` is known where `s_top` is not 0, but the
  return needs `max(det, 1)`. `if nx { px += 1 }`, where `nx` holds only below 2, needs `min(px + 1, 2)`.
- An `every` cannot narrow its types, and an exact-width sentence over `i128` does not fit: `(a - q * b) * 2 <= b` is
  refused for `T = i128`. The sentence of `nearest_divide` goes through `floor_modulo` instead.
- `every` takes 400 even draws, with no way to ask for more cases or for the rare ones (see above).
- A decimal of more than 9 places is refused in an example's comparison, `try(a = 1, b = 3) == 0.111114501953125`, but
  taken as an argument, `b = (1.0000152587890625, 1, 0)`.
- A private function's name takes the name from every local in its module. Adding `fn ends` broke `let ends` in
  the sentence of `crossed`, and a sentence's `let slope` clashed with `fn slope`.
- `puckc` has no command to show the machine code of one function, so it is not clear why a walk along the faces cost
  twice the bracket (100.9 ns against 24.6 ns usual) despite doing less arithmetic.
- Exact width stops at 128 bits. The exact slope sign against a cylinder at 128 m needs up to 243, so
  `Segments.beyond_root` builds them from `mul_wide`. Its two `wrap`s never wrap, but a result's members carry no range,
  so the checker cannot know that `square.high` is below 2^18: `wrap(low.high + wrap(s * square.high))`.
- A condition that leaves teaches nothing from `and`. After `if a >= 0 and b <= 0 { return 1 }` and its mirror,
  `a > 0` does not give `b > 0` for `u128(b)`, so `rising` nests the conditions.
- `Wholes.floor_divide` gives its type's whole range, so a ceiling as `-floor_divide(a = -x, b = under)` cannot be
  negated. `lane_after` writes `floor_divide(a = x + under - 1, b = under)`.
- A line of a sentence does not teach the next: after `all(abs(n.on) <= 2 * about)`, the next line still passes
  `clamp(n.on, -2 * about, 2 * about)` to `Cylinders.nearest`.
- Sentences, examples and a `usual` belong to the function before them. A private helper that a sentence calls must
  stand after the `usual`: placed between, `Cylinders.rounded` took it (`X008`).
- A big constant table is rebuilt in every compile of its module: the extraction tables of `Extracted` (design/boards, 107,648
  entries) take 17 s, and kept in std they ran the fast set out of memory and 13 laws past their limits. A constant is not kept
  between compiles as the module's machine code is.
- A constant is filled by a comprehension, one index at a time, so a table whose order a hash decides cannot be written: a
  magic table would need each index to search for an occupancy that hashes to it, about 200 million trials for the rook. A
  constant that a function fills by writing to it, as a sort or a scatter would, is missing (design/boards, "The magic form").
- `every` draws a vector's lanes together, so a way with a lane at zero never comes by chance. The sentence of
  `nearest_cylinder` takes `upright` and `flat` booleans to ask for ways along the axis and flat across it.
- `puckc format` breaks a long result range at an operator before it breaks the parameters:
  `-> i64 in -2` and `* about_raw..=2 * about_raw {` on the next line. A constant, `beyond_raw`, names the bound.
- One raw step is a literal of 16 decimal places, `0.0000152587890625`. The cylinder's examples pass it as an argument
  and compare `raw(e.on.x) == 2`.
- A function over lanes cannot take its least lane, or name a lane past the second, so `Boxes.inside` is written for
  `Box(3)` alone, though `nearest` and `holds` take two lanes or three.
- An optional call cannot be compared with `none` (`T032`), only a stored optional. An example that an answer is none
  ends with `let _ = inside(...) else { return true }`, then `false`.
- A sum compared and left behind does not bound it. After `if s + ahead >= whole { return ... }`, `s += ahead` still
  grows past `whole` to the checker. A ranged binding says it in one line, and `Sweeps.sweep` writes
  `let next: i128 in 0..whole = s + ahead else { return ... }`.
- `unit64` holds `-2..2`, and a struct's member carries no range, so a share is never known to lie within 0..=1.
  `Boxes.Span` says so in words, and `Sweeps.sweep` takes `clamp(i128(raw(span.enters)), 0, whole)`. A product of
  shares is `-2..2` again: a point at `at + by * (w.share * u) + c * v` is `-42..=42` to the checker, not `-26..=26`.
- `match` is a statement, so a value chosen by variant is a `var` set in every arm, as `gap` in `Sweeps.apart`.
- Integers of different widths never meet without a conversion: `Segments.edge_depth` writes `i128(...)` around each
  of its six operands.
- A function takes one `example`. The cases of `Crowds.pairs`, a face shared at x = 1 among them, sit in one block, the
  second crowd's views named `touch_sweep`, `touch_cells` and so on beside the first's.
- `low + (high - low) / 2` is proved between `low` and `high` where `low <= high` is, but `(low + high) / 2` is not: the
  binary searches of `Crowds` write the second, and `low` and `high` take the range of the crowd to prove it.
- `|` of two packed fields is not proved where `+` is: `(u64(y + bias) << 32) | u64(z + bias)` was refused against the
  return range of `cell_key`, and the same with `+` holds.
- A loop counter is `i32` unless typed: `for dy in -1..=1` beside an `i64` cell needs `for dy: i64 in -1..=1`.
- A function takes one `every`. The sentence of `Powers.power` over rational powers and the one over sums share their
  block, with the second's locals renamed `at_p` and `at_q` away from the first's parameters.
- A `<<` of an unbounded value is any `u64`. Setting a bit in `log2` needs `bits | (u64(1) << (56 - i))` and a ranged
  `let` after the loop, because the checker cannot count the 57 passes.
- `every` cannot draw a variant of an enum. The sentence of `Contacts.gap` draws `kind: u32 in 0..=4` and builds the
  core in `built`, one `if` a kind.
- `match` arms name a variant bare, `box(half) { ... }`, but a value names it with a dot, `.box(half)`, or by its enum,
  `Core.box(...)`. `Supports.support` was refused for `.box(half) {` in its arms.
- A shift by an amount found from the value's own size is not bounded by it. `Contacts.scaled` shifts each lane so the
  greatest comes to 29 bits, then needs a ranged binding a lane to say the lanes fit: `let x: i128 in -edge..=edge`.

Open in this list:

- A private function's name taking the name of a local, and decimals past 9 places refused in comparisons but taken as
  arguments, are rules of the language. They wait for a note with both, its prior art and its cases, and its judges.
- Of the wraps, sats and `max(..., 1)` divisors that check without their guard, 87 are gone from std, each leaving every
  image the same. 47 more across `src` check without theirs but change some image, so each is read before it goes. The
  list and the tools are in design/clock/guards on the branch steam-clock-zen4.
- Two-term facts, as `r >= b - r` and `det > 0` above, are not kept.
