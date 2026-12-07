# Field lattices

The simulation's ground lattices (`FieldLattice` in `Puck.Physics`, authored as `state.lattices` rows) and the way their
values reach the renderer. The standard's runoff (`rainfallRunoff` in `worlds/standard/rainfall.puck`) is the forcing
case: a lattice of standing water that rain fills, `flow` runs downhill, and the waystation lab's pools and gutter
show. The [physics skill](../../.claude/skills/physics/SKILL.md) maps the code.

## A changed cell costs a cell

**The gap.** The wire carries only the cells that changed (`FieldLattice.TakeDeltas`, turned into `FieldCellDelta`s
by `WorldDocument.FinishSnapshot`), and the client widens them back to the whole row three times:
`WorldDocumentStateView.ApplyFieldCells` reports the whole row as moved, the state mirror converts every element of it
(`WorldDocumentStateView.ReadRow`), and `WorldShadeFields.Follow` copies the row into a new array, which the
`SdfShadeField` constructor copies again. Then the frame's sampled table (`SdfWorldTables.PackFrameSampled`) packs
every section again, every field's whole values among them, whenever any input changed, and compares every word
against the region; only the GPU upload is narrowed, by `GpuRegion.Write`'s runs. In the lab that is 8,128 cells
converted, copied twice and repacked on every lattice step.

**The question.** Which cells of a lattice changed since a reader last looked?

**What answers it today.** The authority's per-cell delta set (`m_deltas`, `TakeDeltas`) and the whole field's
`ValueRevision`; nothing on the client keeps either.

**The design.** The deltas carry through to the GPU. The client view holds each field's cells once, as the floats the
renderer reads, applies a delivered delta in place and widens the field's dirty range (its first and last changed
cell since the range was last taken). A shade program's field binding reads that view directly rather than through a
mirror slot, so the mirror converts nothing for it. `WorldShadeFields` hands the renderer the view and the range,
allocating nothing. The sampled table is packed by sections, each with its source's revision: an unchanged section is
not packed again, and a field's section writes only its dirty range, which the region's runs then upload.

**Neutral default and authored surface.** None: delivery is not authored.

**Budget.** CPU work a step proportional to the cells that moved. Decay writes every wet cell each step, so in a
downpour the work follows the wet cells, not the lattice.

**Done when.** A host trace over the lab's downpour shows no `WorldShadeFields` allocation and no whole-table repack on
a lattice step (`host.frames` and an allocation window), the GPU upload's words a step follow the moved cells
(`world.counters`), and the pools still follow the water (a capture after `rainfall.set 0` and a minute of drying).

## Paint is priced by its work

**The gap.** A lattice's paint may hold at most 256 rows (`WorldFieldCapacity.MaxPaint`, checked by the topology
validator with no diagnostic code). Paint runs only at a reseed and after a draw pass (`FieldLattice.Reseed`,
`FillFromDraw`), never per step, and a fill's cost is the columns it touches times its own per-column work (a stroke's
segments, a noise's octaves), so the count bounds neither the work nor the document. The standard's runoff met it: a
fall painted as bands a cell wide passed it, so `rainfallRunoff` paints a fall as one stroke whose soft edge ramps
across the lattice, and a channel as strokes a metre and a half long, so its floor falls in steps.

**The question.** What does a lattice's paint cost, and what lets a channel's floor fall smoothly?

**What answers it today.** The row count, which answers neither.

**The design.** The count is deleted. Each fill reports its price at a reseed (the columns it touched times its
per-column work), and the lattice's paint price is a `world.counters` row, so an author sees what a paint costs a boot
without a refusal: paint is authoring work, which may use the machine's headroom. A stroke takes a value at each of
its points (`values`) and interpolates along its length, so a falling channel is one stroke, and `rainfallRunoff`
paints its channels so.

**Neutral default and authored surface.** A stroke with one `value` paints as today. `values` is the new authored
field.

**Budget.** No per-step cost. A channel as one stroke costs fewer columns than its steps did.

**Done when.** The lab's channel paints as one stroke a channel, its floor falls smoothly to the drains (the runoff's
water runs the whole gutter in a capture after a minute of rain), and the paint price row reads the lab's paint.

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

**Budget.** Two more rows that move where the water moves; [the delivery above](#a-changed-cell-costs-a-cell) makes
their cost the moved cells'.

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
