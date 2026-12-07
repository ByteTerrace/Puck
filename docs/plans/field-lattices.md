# Field lattices

The simulation's ground lattices (`FieldLattice` in `Puck.Physics`, authored as `state.lattices` rows) and the way their
values reach the renderer. The standard's runoff (`rainfallRunoff` in `worlds/standard/rainfall.puck`) is the forcing
case: a lattice of standing water that rain fills, `flow` runs downhill, and the waystation lab's pools and gutter
show. The [physics skill](../../.claude/skills/physics/SKILL.md) maps the code.

## A lattice's water has a direction

**The gap.** A running gutter shades as standing water. `StepFlow` works out each neighbour pair's flux and keeps only
each cell's net in scratch (`m_flowDelta`), so nothing records which way water moves; and a shade program cannot take
a lattice row's slope either, since `gradient` refuses `field` (PUCK126, "reads 'field' of its point, which has no
derivative", in `SdfShadeProgram.Gradient`). The gutter carries its water to the drains in the simulation and shows
still water ringed by the drops.

**The question.** Which way, and how fast, does a lattice's water move at a point a program shades?

**What answers it today.** Nothing outside `StepFlow`'s scratch.

**The design.** `flow` writes its net flux along each axis, the sum of its pairs' fluxes through a cell's faces, into
two rows the author names (`flux: [x, z]`), in fixed point like every other write, so replay stays exact and the rows
reach the renderer as any row does. `gradient` gains `field`'s rule, the bilinear interpolant's derivative, so a
program can take a row's slope. The standard's `pooled` carries its rings along the flux where it is strong, so a
running gutter streams.

**Neutral default and authored surface.** `flow` with no `flux` writes nothing more. `rainfallRunoff` names its flux
rows and `rainWet` takes how strongly flow streams the rings.

**Budget.** Two more rows that move where the water moves. The sampled table follows their delivered cell changes.

**Done when.** A presented burst of the gutter shows its ripples moving toward the drains, and
`test worlds/debug/labs/waystation-tests.puck --reproduce` holds its replay with the flux rows recorded.

## A lattice learns its cover from the authority's field

**The gap.** The runoff's cover is authored twice: the roofs stand as geometry, and `rainfallRunoff` takes their
footprints again as `sheltered` rectangles, painted as `runoffCover`. The simulation cannot read the render's ground
window, which is presentation (float, asynchronous, following a view; [the system map](system-map.md#rejected-merges)
rejects the water's bed from the drawn ground for the same reason). And the rain a roof catches adds nothing to the
ground under its eave.

**The question.** Which of a lattice's cells does the rain reach, and where does the rain a cover catches go?

**What answers it today.** The authored rectangles. On the authority, the contact field (`WorldSolidField`, fixed
point, deterministic) answers what solid stands at a point, and the placement ground (`WorldPlacementStamp.GroundOf`)
searches a column of it for the ground under a candidate.

**The design.** A `cover` fill, evaluated where the other fills are (a reseed), searches each cell's column of the
authority's contact field upward from the lattice's surface, as the placement ground searches downward, and writes
the height of the first solid over it, or zero where the sky is open. A cell with a cover takes no rain on its ground;
the rain on its cover runs down the cover's own heights to its low edge and falls onto the open cell beyond, so an
eave's drip line gathers its roof's water. `rainfallRunoff` loses `sheltered`.

**Neutral default and authored surface.** No `cover` fill, no cover. The fill takes `top`, the height its search starts
from.

**Budget.** One column search a cell a reseed, on the authority, as the placement ground does a candidate.

**Done when.** The waystation's runoff dries under the hut and the porch with no rectangle authored, its eaves' drip
lines carry pools after a minute of rain, and the replay test holds.
