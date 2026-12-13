# The gallery water feature

Outside the gallery’s east wall, a glacier lies in the shoulder of a hooked
rust-red peak. Meltwater threads the exposed stone and gathers on a shallow
shelf. It folds over the lip in one long turquoise sheet, then hits a dark
plunge pool. Mist lifts from the splash and drifts along the cliff. It gives
visitors a visible clue to the water returning to the air. Rain on the lower
shelves and snow on the high ledges show how it comes back down.

![A hooked glacial peak and waterfall beside the gallery’s east windows and lifts](01-establishing.png)

The gallery sits across a strip of dry meadow from the pool. From the outdoor
path, the hooked summit, continuous melt rill, pale fall, and dark pool read
in that order. The cream and ochre building is small against the cliff. Its
teal ribs hold two inset lift tracks between the window bays. The warm rock
and chunky civic forms carry forward the selected
[Canyon Workshop direction](../valley-and-gallery.md#selected-art-treatment).

Build the snow, rain, water, and ice looks first. Give each its own shape and
rhythm in motion before wiring the full cycle from melt to precipitation.
The paintings establish the view and the materials. The scene layout and
cycle are authored separately. [Rendering and water scope](../../../plans/rendering-and-water.md)

## Ice

At gallery distance, the glacier reads as a single blue mass held in a
rock cradle. Its long shoulders lean downhill. Close up, a few deep wedge
crevasses cut into the joined slabs, and two small drips at the wet toe
merge in a rill. The ice has ivory sun planes `#F3EACE`, pale mint facets
`#A9D9D1`, blue interiors `#377FAB`, and indigo cuts `#29385E`. Keep the
matte snow cap rounded where the ice underneath breaks sharply.

Union broad signed-distance slabs into one grounded mass and subtract
tapered crevasses. Give the ice a banded material with cool interiors and
restrained transmission on thin edges. Ink the deepest cuts and the dark
contact with wet rock. Animate the drips independently, with a brief stretch
and break before they reach the rill. Over the longer melt, the ice toe
recedes along the exposed bed. Start from the standard’s `glacierMass` and
`glacierPalette`. [Standard water source](../../../../worlds/standard/water.puck)

## Water and the waterfall

The fall has three distinct shapes along its length. Water rolls over a
dark wet lip in a broad convex fold. Long tapered hooks of cream foam pull
down the teal sheet as it accelerates. At impact the hooks break into short
strokes, an uneven foam collar, and outward ripples. From the gallery the
sheet reads as one turquoise stroke with a bright foot. Up close the pool
has a lagoon core `#12535D`, clear mint margins `#78C7A8` over ochre stones
`#C99451`, and broken ivory foam `#FFF0C8`. The falling body is
`#209E96` with a narrow `#6AC2B7` rim.

Use signed-distance cuts for the rill, lip, and shallow-to-deep pool bed.
Use a connected curved surface for the main fall, with a water material
whose flow stretches the painted foam hooks downhill. Let depth above the
bed drive pool colour. Keep flat breaks in the surface reflections so the
stones still show through the shallows. Place dark ink on the cliff’s wet
seam and bank contacts, and let the water silhouette come from the teal and
ivory bands. Put short-lived spray particles at the foot and let rings
travel outward across the pool surface. The standard’s `fallsRibbon`,
`fallsFlowLayer`, and `waterGlass` are starting points for that treatment.
[Standard water source](../../../../worlds/standard/water.puck)

## Evaporation and mist

The visible plume is condensed mist and fine spray over the plunge. It
starts in pearl-blue clumps behind the bright impact drops, peels sideways
into uneven lavender wisps, then thins until the cliff shows through.
From the lift the plume is one low soft shape alongside the sharp fall.
At the bank, open gaps separate the drifting layers and the source stays
visible. Use pearl `#D9E4EB`, blue-gray `#9DBACA`, and muted lavender
`#A79ABB` for the sheared edges. Keep the motion slow enough to distinguish
it from the brief ballistic spray.

Anchor an authored density volume just above the plunge, using overlapping
lobes and a taper that opens holes downwind. Use a few distinct density
steps with feathered edges. Leave the mist un-inked and keep the ink on the
stone and water contacts. The bright drops belong to the splash emitter.
Use `impactSpray` as the starting point for the volume and check the view
through the cabin glass. [Standard water source](../../../../worlds/standard/water.puck)

## Rain

Against the shaded lower cliff, rain reads as sparse, slanted blue-gray
strokes at staggered depths. A few pale leading dashes `#C2DADE` enter
softer strokes `#7997AA`. From inside the gallery the shadowed canyon is
the backdrop for that direction. Near the ground, rebounds and broken rings
show which drops struck a steel-teal puddle `#435F66`. Leaves and exposed
stone retain their shape, with a narrow `#735446` damp band where water
collects. The drops cross the view quickly. Rings start small, widen, and
break up while crowns collapse back into the puddle.

Use a regional particle emitter for the streaks, with authored wind angle
and size variation. Where a drop meets the ground or water, choose the
contact response. Use an actual shallow signed-distance depression for the
ledge puddle. Give its material the ripple rings and darken the neighbouring
rock with a wet material band. The pale streaks are the rain’s linework.
Keep the ink on the ledge and outer waterline so the sky stays open.
[Weather composition](../../../decisions/engine-design.md#weather-is-a-regions-composition-of-generic-pieces)

## Snow

At gallery distance, new snow shows up first where it sticks. Soft matte
caps interrupt the dark high ledges and round off the boulder tops.
Against plum rock, scattered ivory flakes give the high air a slow drift.
Close by, most flakes are soft flecks, with an occasional tiny lobed shape.
The mantle has a warm ivory face `#F4E7D6`, periwinkle overhangs
`#9EA1C7`, and lavender lee shadows `#707B9D`. Below a rounded lip,
exposed blue ice `#4399B8` retains its hard, angular facets. Flakes tumble
and collect gently on sheltered ledges.

Use rounded signed-distance caps that intersect rock and ice and thin out
over steep faces. An opaque, matte material with broad cel bands gives
settled snow its soft bulk. Ink the underside where it meets the ledge and
leave the lit crown open. Use sparse drifting particles sharp enough to
read at close range. The first visual pass can use authored accumulation
shapes while the weather is exercised independently.
[SDF material authoring](../../../rendering/sdf/authoring-scenes.md#materials-and-scopes)

## Views from the gallery

The climbing-wall end of the east hall gives visitors a head-on view after
they step off the mat. A broad rounded window frames the flow from the ice
to the pool. The holds and mat sit at the edge of the view, outside the
walking lane.

Both viewing lifts travel in adjacent tracks recessed into the east wall.
Each car has glazing on its two viewing faces. From the outward pane a
rider sees the canyon. Turning to the inward pane reveals the gallery hall
and its landings. Keep the structural posts and guides at the sides, with
a handrail below the main sightline. Limit bright glass reflections to
short, faint marks so they leave the waterfall and the weather legible.

At the low stop the fall towers above the car, with the foam collar seen
nearly edge-on and the mist passing in front of wet rock. At the high stop
the eye can follow the upper rill to the lip and look down on the spread of
the pool. The lower shade and the near bank move down in the view as the
car rises. At night, cool moonlight picks out water and ice edges. Warm
light stays close to the gallery windows, cars, and footings.

## Engine gaps

These are questions for the implementation lane to check against the current
renderer and authoring surfaces. The references point to starting places
for the checks.

- Can the same pool material keep the mint shallows clear over warm stones
  and the plunge pocket dark from both lift heights, with authored depth
  bands stable at grazing angles and when the eye crosses the waterline?
  See [the eye inside a medium and water shading](../../../plans/rendering-and-water.md#stream-3-water-engine-gaps-and-moving-cutters).
- Can the fall’s authored flow carry a single foam pattern across the lip
  and stretch it as it accelerates, then break the foam into surface ripples
  where that same sheet lands? [Flow field source work](../../../plans/rendering-and-water.md#16-sampled-field-row-flow-source-in-sdfflow-w2)
- Can the presentation particles keep rain streaks and near snow legible
  during a lift ride, resolve their contacts with the canyon and pool, and
  spawn the corresponding crowns or ripple rings at the strike point?
  [Presentation particle pool](../../../plans/rendering-and-water.md#15-gpu-presentation-particle-pool-with-sdf-brick-collision-and-glass-front-face-split-w3)
- Can an authored mist volume keep irregular density bands, open gaps, and
  wet-rock contrast from both heights while it drifts across the cliff and
  overlaps the spray particles? [Standard water source](../../../../worlds/standard/water.puck)
- Can the lift use separate inward and outward glazing while keeping water,
  mist, and precipitation in the correct depth order during travel and at
  night? [Glass rendering](../../../rendering/sdf/lighting-and-shading.md#glass)
- Can an author set distinct cel bands and ink weights for ice cuts, matte
  snow, and wet wall contacts at several distances, with the strongest
  contours staying stable in motion? [Authored shading](../../../rendering/sdf/lighting-and-shading.md#shading-switches)

## Concept art review

Codex generated and judged the panels as the primary artist under this
brief. These are artist verdicts. The lead’s checking review is pending.
The audit follows the [concept art policy](../README.md#concept-art-review)
and [visual bar](../README.md#the-visual-bar). I checked attachment, continuity,
physical coherence, consistent landmarks and design, perspective, seams,
and fixed facts about the setting. The panels contain no posed characters,
so the character, turnaround, and anatomical checks apply here through the
repeated setting, lift design, and guide alignment. The cabin panels show
low and high positions. They establish a sightline for each end of the
ride, and the build will show how the view feels through the travel between
them.

| Panel | Artist verdict and evidence |
|---|---|
| [01 · Exterior](01-establishing.png) | Pass. The grounded ice feeds one downhill rill, the fall meets the pool beneath its lip, and mist trails from the impact. The path stays dry. Two cars sit on separate full-height guides tied to the east face. Four window bays, warm strata, two moons, and the hooked crest establish the repeated landmarks. The bank and new rail attachments read continuously. |
| [02 · East hall window](02-east-windows.png) | Pass. Bolted holds and the mat identify the climbing-wall end. Floor, sill, and window jambs agree on the eye-level camera. The flow remains continuous from the glacier to the pool. Faint glazing reflections follow the edges, and the dark frame leaves the central sightline open. |
| [03 · Low lift](03-lift-low.png) | Pass. A near-level pool and tall cliff convey the low stop. The ochre rail meets the cream cabin frame, with a separate warm landing glimpsed through the inboard glass. The foam collar meets the base of the sheet, and the mist drifts along wet rock above the pool. The dry path and right bank carry through from the exterior. |
| [04 · High lift](04-lift-high.png) | Pass. The guide and cabin rail frame a steeper look down onto the pool, with a lower shade visible below the car. The shallows trace the contained pool and the bank joins a dry path. The hooked crest and outlet remain aligned above the fall. The meadow repair follows the existing ground and leaves a continuous bank. |
| [05 · Ice](05-ice.png) | Pass. Blue slabs join at the head, deep fracture wedges give them thickness, and the toe rests on a dark rock bed. Two drips meet the same downhill rill. A matte white cap and angular blue facets hold their shape in the close perspective. Contacts at ice, rock, and water are clean. |
| [06 · Waterfall](06-waterfall.png) | Pass. The curl follows the rock lip into one sheet. Froth stretches downhill, rebounds at the contact, and spreads in foreshortened arcs. Ochre stones show through the mint edge with a stable waterline. The inked rock and clear foam bands carry the same material hierarchy at a smaller scale. |
| [07 · Mist](07-mist.png) | Pass. The cropped sheet and bright upward spray meet the pool at one point. Behind them, overlapping lavender lobes break up downwind, leaving the warm strata visible. Dark wet rock and broken reflections establish the water plane. The soft edges lose density without a cutout. |
| [08 · Rain](08-rain.png) | Pass. Drop slants share a wind direction, with different contrast against cliff and sky. Rebounds sit on the shallow pool, and the broken rings flatten with the viewing angle. The irregular wet edge follows the stone shelf. Warm rock stays legible behind the shower. |
| [09 · Snow](09-snow.png) | Pass. The snow cap settles over the same angled rock ledge and glacial face, with deep periwinkle at the overhangs. Flakes reduce in size into the blue-gray distance. A few close flecks cross the foreground and the warm ledge retains a distinct outline. |
| [10 · Day](10-day.png) | Pass. The morning view holds the exterior camera, two lift tracks and car positions, crest, rill, pool, path, and moons. Clear shallow water and softer apricot stone remain distinct. Water and architectural contacts retain their edges through the relight. |
| [11 · Night](11-night.png) | Pass. The same silhouettes and water contacts hold in moonlight. Two moons read against indigo sky. Warm car and hall light stays local, while cool bands separate the rill, fall, pool, and mist from their surroundings. The paths and joints stay legible in shadow. |

The first exterior put both cars on one track. The first high lift added a
stream beside the footpath. The earlier mist formed parallel fabric-like
ribbons, the earlier rain showed a distracting bridge and fall, and the
earlier snow repeated oversized flake icons. The retained panels correct
those issues. [Generation prompts](prompts.md)

[Art and visual design](../README.md)
