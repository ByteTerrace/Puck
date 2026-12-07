# The waystation lab

Owner: the Steam Machine's pairing session.

The waystation lab (`worlds/debug/labs/waystation.puck`) is the highland lab's sibling. The highland proves
procedural generation under a clear sky. The waystation puts rain over a small procedural place and proves that the
engine carries it: falling streaks, splashes and ripples, wet and puddled ground, shelter under roofs, runoff and
drips, fog, low light whose reflections show the wetness, rain on and through glass, and rain's sound. It must hold
60 FPS at 1920×1080 on the Steam Machine (Vulkan) while all of it runs.

Rain is a world recipe, never an engine feature
([the weather decision](../decisions/engine-design.md#weather-is-a-regions-composition-of-generic-pieces)). The
engine gains generic mechanisms; the recipe that turns them into rain is `worlds/standard/rainfall.puck`, which any
author imports.

## The place

A way-keeper's station on a mountain road, on a wet night. A cobbled yard lies on a shelf cut into the hillside, with a
low retaining wall on its downhill edge and a rock slope above it. The station is a small stone hut with a deep-eaved
slate roof and one lit window. A glass-roofed porch runs along its front, with a bench and crates under it. Three
lanterns on posts follow the road across the yard. A stone trough stands by the wall, and a gutter along the yard's
uphill edge carries runoff to a grated drain. The road arrives from the dark at one end and leaves into fog at the
other; the far ridges are silhouettes.

**Look intent.** The gallery's painterly treatment at night: a cool dominant palette (slate blue, deep teal, wet
charcoal) against small warm accents (the lanterns' orange, the window's cream), the gallery's accent family. Big
value masses first: a dark hillside, a mid-value wet yard that carries the lanterns' reflections, and a lighter fogged
sky. Rain is drawn as the water pack's rain panel draws it: thin pale streaks at a slight slant, small crown splashes
and rings on standing water.

**References** (other people's work, kept out of the repository):

| Reference | Traits to take |
|---|---|
| [The water pack's rain panel](../game/art/water-feature-pack/08-rain.png) | Thin slanted streaks, crown splashes, rings on a pool, wet rock a value darker. |
| [The water pack's night panel](../game/art/water-feature-pack/11-night.png) | Indigo night, warm windows, a lit path. |
| The Legend of Zelda: The Wind Waker, Windfall Island at night in the rain | Readable streaks over flat colour masses, lantern light pooling on wet stone. |
| Ghost of Tsushima's storms (Sucker Punch) | Lantern light caught by streaks, fog closing the distance, wind-slanted rain. |
| Photographs of wet cobbles under sodium street lamps | Long vertical reflections of each lamp, dry strips under eaves, puddles as mirrors in the low spots. |

## What it stresses

| Capability | Where the place shows it |
|---|---|
| Generated particles, lit by the sky and by local lights, drawn after the opaque image | Streaks across the yard, brightest round the lanterns. |
| Particles born where others land | Crown splashes on the cobbles, the roof and the trough. |
| Particles born in authored shapes | Drips off the eaves and the porch's edge. |
| The ground's heights, read by particles and shading programs | No streak, splash or wetness under the roof and the porch. |
| A field lattice read by a material's shading program | Puddles standing in the yard's low cells, the gutter running. |
| Regional state coating materials before lighting | Darker, glossier stone where it is wet; dry stone under cover. |
| Screen-space and environment reflections on a coated surface | Lantern and window reflections on the yard. |
| A flow layer on glass | Beads and runs on the porch roof and the window. |
| Particles composed by depth with glass | Streaks seen through the porch roof and the window. |
| Atmosphere bound to state | Fog thickening with the rain's intensity. |
| Synthesised sound bound to state and to shelter | The rain's hiss outside, the drumming on the porch glass, the quiet indoors. |
| A drainage lattice over a procedural bed | Water gathering downhill and leaving by the drain. |

## Research

A research round gathered independent sources for each mechanism. Each bullet names what the lab takes from them.

- **Stored pool or generated particles.** Wicked Engine
  ([GPU-based particle simulation](https://wickedengine.net/category/devblog/2017/11/07/gpu-based-particle-simulation/index.html))
  and AMD ([Holy Smoke](https://www.slideshare.net/slideshow/holy-smoke-faster-particle-rendering-using-direct-compute-by-gareth-thomas/35656271))
  keep a particle buffer with dead and alive lists and a GPU-written indirect draw. Latta
  ([Building a Million Particle System](https://www.gamedeveloper.com/programming/building-a-million-particle-system))
  notes that a stateless system, whose position is a closed form of start values and time, cannot react to a dynamic
  environment. Rousseau and others ([GPU Rainfall](https://classes.cs.uchicago.edu/archive/2022/fall/23700-1/papers/gpu-rain.pdf))
  and NVIDIA's rain sample ([Tariq](https://developer.download.nvidia.com/SDK/10/direct3d/Source/rain/doc/RainSDKWhitePaper.pdf))
  take a middle path for rain: a fixed population in a box round the camera that wraps, with no birth or death lists.
  Puck generates: a particle whose motion has a closed form stores nothing ([the design](#generated-particles)).
- **Counts and physical scale.** Marshall and Palmer's distribution gives about 250 drops over 1 mm a cubic metre at
  10 mm/h ([raindrop size distribution](https://en.wikipedia.org/wiki/Raindrop_size_distribution)), and the Atlas fit
  a fall speed of 6.6 m/s at 2 mm and 9.1 m/s at 5 mm, so a streak is 11 to 15 cm long at a sixtieth of a second.
  Shipped rain draws far fewer than the true density: 10,000 to 20,000 drops (Rousseau; Tatarchuk,
  [Artist-directable rain](https://advances.realtimerendering.com/s2006/Chapter3-Artist-Directable_Real-Time_Rain_Rendering_in_City_Environments.pdf)).
  Garg and Nayar ([Photorealistic rendering of rain streaks](https://www.cs.columbia.edu/CAVE/publications/pdfs/Garg_TOG06.pdf))
  give a streak's opacity as the drop's diameter over the distance it falls in the exposure, about 2 %.
- **Shelter.** Lagarde ([Water drop 2a](https://seblagarde.wordpress.com/2012/12/27/water-drop-2a-dynamic-rain-and-its-effects/))
  draws a 256² depth map over a 20 m box from above; Wicked Engine draws a one-cascade shadow camera into its shadow
  atlas; Rousseau stores height and normal. None tilts the map with the wind. Puck's map lies along the transport
  direction, so slanted rain wets under an eave as far as it really reaches.
- **Wet surfaces.** Water's index of 1.33 gives a reflectance of 0.02 at normal incidence. Lekner and Dorf
  ([Why some things are darker when wet](https://fermatslibrary.com/s/why-some-things-are-darker-when-wet)) measure
  wet albedo at about half of dry for porous materials. Lagarde
  ([Water drop 3b](https://seblagarde.wordpress.com/2013/04/14/water-drop-3b-physically-based-wet-surfaces/)) darkens
  by a porosity taken from roughness and raises gloss; Naughty Dog
  ([Uncharted 4](https://www.advances.realtimerendering.com/other/2016/naughty_dog/NaughtyDog_TechArt_Final.pdf)) uses
  wetness and porosity, darkens toward the squared base colour and flattens the normal when soaked. The sources
  disagree on the darkening's strength (0.2 to 0.6), so it is an authored parameter.
- **Ripples.** Tatarchuk simulates one wave texture; Lagarde bakes a ring texture. An analytic ring per hashed cell
  needs no texture ([a Godot shader shows the form](https://godotshaders.com/shader/rain-drop-floor-effect/)); the
  standard's program uses that, as a `.puck` shade template.
- **Glass.** Kaneda and others ([Animation of water droplets on a glass plate](https://home.hiroshima-u.ac.jp/kin/publications/CA93/wdroplet.html))
  run a droplet when its mass passes a threshold and leave a trail. A stateless form hashes static beads on a grid and
  moving drops in tall cells, and refracts by the bead's normal. The standard's glass layer is the stateless form.
- **Sound.** Farnell's rain patches (*Designing Sound*, practical 15) build rain from filtered noise, an impulse model
  and band-pass resonators for a window. Minnaert's resonance gives a bubble of 1 mm radius 3.26 kHz
  ([Minnaert resonance](https://en.wikipedia.org/wiki/Minnaert_resonance)). OpenMW drives weather sound by the share
  of the rain's depth map that is open ([merge request 1328](https://gitlab.com/OpenMW/openmw/-/merge_requests/1328)).
- **Fog and local lights.** Sun and others ([A practical analytic single scattering model](https://www.cs.columbia.edu/~bosun/sig05.htm))
  give a point light's glow in uniform fog in closed form. Tariq lights each streak by the directional and point
  lights at its vertices.

## Design

Each mechanism below names its neutral default, the authored surface that sets it, and the systems it reuses.

### Generated particles

**Problem.** Nothing draws many small moving things. The water plan's W3 designed a stored pool stepped each frame.
Rain does not need one: a drop falling at a steady velocity has a closed form.

**Proposal.** `render.particles` is a list of emitters. An emitter's particle is generated, never stored: its place
is a closed form of the emitter's seed, the particle's index and the presented time, hashed by the integer PCG the
kernels already share. Three kinds of birth:

- **A fill** tiles a world-anchored periodic lattice with particles moving at the emitter's velocity. Each view draws
  the lattice's image nearest its camera, so two views see the same particle in the same place. An emitter that
  `lands` stops each particle at the surface under it and draws none whose path back to the sky is covered
  ([the ground window](#the-ground-window)).
- **A burst** is thrown where a landing particle met the surface: `count` pieces, each a ballistic arc for `life`
  seconds, placed by the time since the landing, which is the depth the particle's closed form has fallen below the
  surface divided by its fall speed. Nothing is stored and no event is raised.
- **An anchored emitter** stands its cell at a world position (`at`) instead of about each view, and every view draws
  that one cell. With `accelerates`, a particle starts each crossing of the cell at rest and gathers speed steadily,
  as a thing let fall does, and its landing time is the closed form of that fall. The two make a drip line: a thin
  box under an eave whose particles fall from the lip, land and splash. A particle from an anchored cell is hidden
  only below the surface under it, since it does not come from the sky.

- **A mote** of a form band is born on the band's real surface where its front reaches, and flies off it or onto it
  (`sdfParticleMote`). It is the fourth birth: the form bands' motes had a pass of their own, and they now share this
  kernel's walk, light and dispatch.

Particles are drawn by a compute kernel (`passes/sdf-particles.comp.hlsl`), one invocation a particle, the emitters'
first and the motes after, which the composite's recorder dispatches before the composite. A particle is a streak
along the path it covers in the emitter's exposure time, or a point; each texel along it holds the particle for its
width's share of the path, so a streak carries its particle's light however long the exposure draws it. The kernel
walks the streak a texel at a time and adds its light to the composite's particle light
(`frame/sdf-particle-light.hlsli`), a fixed-point buffer of one or two output pixels a texel by the view's quality,
which the composite adds before the exposure, outside the temporal history, so the bloom spreads it. Each particle is
lit by the sky's radiance overhead, by the air's directional lights and by the point lights of the light grid's cell
that holds it, by an authored share and phase. A step behind the surface the composite composes at its pixel is
dropped.

**Behind glass.** The light has two layers a texel: what is seen directly, and what lies behind the glass the pixel
shows. A step past the distance where the pixel's glass starts adds into the second. The glass pass writes, for every
pixel it shades, where its glass starts along the ray, where its refraction sends the ray, how wide its frost blurs
and what share it passes (`sdfGlassThroughPack`, two words a pixel of the glass image), and the composite reads the
behind layer there, over the frost's disc, tinted by that share (`sdfCompositeParticlesBehind`). A streak behind a
pane is refracted, frosted and tinted with what else shows through it, and stays out of the temporal history.

**The closed form.** The field repeats every cell and stands in the world; a view draws the copy of each particle
nearest its camera. A particle's speed is the emitter's plus one of 256 steps of its spread, so after `n` whole
crossings and a share `φ` of one more it stands at `home + (n + φ)(1 + m/256)` cells, exactly, with `n` known only
modulo 65,536. The host integrates the drift at the presented tick with `PresentedTick.Integrate`, whose rounding
does not grow with the run, and writes it into the pass block each recording, so the frame's sampled table stands
while the particles move. Each crossing of the emitter's fastest axis takes a new place on the other two.

**Why generated.** No bytes and no step: the cost is the draw. Any number of views share it, replay is exact, and a
zone's weather costs nothing while no one looks. A stored pool is needed only for motion that integrates a sampled
field or answers a collision with a bounce or a rest, which is the water plan's spray on the basin's steps. That
remains [W3](water.md#w3-the-presentation-particle-pool)'s second step and joins this kernel as a fourth birth kind,
as [the weather decision](../decisions/engine-design.md#weather-is-a-regions-composition-of-generic-pieces) says.

**Neutral default.** No emitters. An emitter's defaults are a white unlit disc of one unit that does not move.

**Authored surface.** `render.particles[]` (`WorldRenderParticles`) carries `name`, `extent`, `velocity`, `density`
(bindable to state), `speedSpread`, `exposure`, `width`, `scatter`, `phase`, `emission` and `luminance`, `fade` and
`seed`, `lands` (false), `burst { count, life, speed, lift, gravity }` (none), `at` (absent: about each view),
`accelerates` (false) and `yaw` (0: the cell's turn about the world's up). A view draws at most its quality tier's
particle budget (`particles { budget, lightTexel }`, up to `SdfParticles.MaxParticles`), shared out by need:
an emitter that wants no more than an even share of what is left takes what it wants and the rest split the
remainder. One held to less keeps its density in a smaller cell, or, anchored, keeps its cell at a lower density.

**Reuses.** The frame's sampled table carries the emitters and the form bands; the sky interface's sets bind what the
kernel reads, the glass image and tiles among them; the light grid, the air's lights (`sdfAirBodies`) and the sky's
environment light them with the air's own phase function (`sdfAirPhase`); the surface transport gives the opaque
distance, and the glass pass's own refraction where a pane stands in front of it.

**Why compute, not a blended draw.** A graphics pass can only replace its target (`ShaderPipelineBlend.Additive` is
refused, and neither backend's pipeline description carries a blend). The motes already added light through a
fixed-point buffer with `InterlockedAdd`, so a second route to the same sum would have been a second system. The price is
the buffer's grid: at two output pixels a texel a streak is at least two pixels wide and soft, and at one the buffer and
its atomics are four times as many, which each tier chooses.

### The ground window

**Problem.** Particles, coatings and sound all ask what stands over a point: where a falling thing lands, and whether
a surface is open to the sky.

**Proposal.** The answer already exists on the CPU: `WorldGroundHeights` derives the highest static surface over each
column of a lattice, for the map. `render.ground` asks the renderer to keep that product in a window about the eye
and carry it in the frame's sampled table, where every kernel reads it (`frame/sdf-ground-lattice.hlsli`):

- `WorldGroundWindow` follows a focus for both readers. It derives again when the focus has moved half a tile or the
  field changed, on a worker, and hands over each tile as it lands.
- A particle emitter that `lands` stops at the height under it, and walks its path back toward the sky through the
  window (at most eight columns), so a slanted fall is shadowed by what stands upwind of it.
- A shade program reads `surface.overhead`: the metres of anything standing over the point, sampled a cell out along
  the surface's facing so a wall reads the cover over the air beside it. A frame none of whose programs reads it
  looks nothing up.

**Neutral default.** No window: nothing is derived, a particle lands on nothing and `surface.overhead` reads zero
(open).

**Authored surface.** `render.ground { reach, cell, top }`: the half-span about the eye, the column pitch and the
height the search starts from.

**Reuses.** `WorldGroundHeights` and its content-keyed tiles; the frame's sampled table; the map producer, which now
follows its focus through the same `WorldGroundWindow`.

**What replaces it.** A height lattice was chosen because one product answered the map, the landing and the cover
over a surface with no pass of its own. Its shape (one static height a column about the first view) limits every
reader, and the world's shadow solution already answers the same question for lights, so shelter becomes a depth
entry along the rain's way ([rendering's P24](rendering.md#p24-rain-shelter-along-the-way-the-rain-falls)), and the
map keeps the heights.

### Coatings

**Problem.** The weather decision routes wetness and puddles into a material's shading program through lanes and
parameters. A program needs to know how wet the region is and whether its surface is under cover.

**Proposal.** Both are stamp inputs, and the recipe is `.puck`:

- How wet the surfaces are is a state row a rule eases toward the rainfall, carried to the programs by a named render
  lane.
- Cover is `surface.overhead`.
- The standard's `wetted` shade template follows a row's own program in its `shade` list, so it reads what that
  program wrote (`material.*`) and the cel treatment after it lights the result. It darkens the colour and sets the
  gloss between the row's dry values and a wet film's. `pooled` follows it on a row whose look names the water it
  stands in: a pool lies flat over the surface's relief, mirrors, and carries rings from a cell pattern on the
  shading clock. `rainWetted(base)` wraps a row with both, or with the film alone where the look names no water.
- The pools stand where the runoff does. `rainfallRunoff` is a ground lattice of standing water over a procedural
  bed: the rain adds to every open cell, `flow` runs it down the bed's fall into hollows (basins sunk into a raised
  ground where noise passes a threshold) and along channels to drains, and a decay soaks it away, slowly while it
  rains and faster after. `pooled` reads the water with the shade language's `field`, which the renderer carries for
  every row a shade program reads (the frame's sampled table, keyed by the name's hash). The lab's yard falls to a
  gutter cut along its foot with four grated drains.
- A pixel pays for a term only where it shows. A conditional in a shade phase computes its costly side under a
  branch in the specialized program (`SdfShadeHlsl.LazySides`), so `pooled` reads the water only on level open
  ground and the rings only in a pool while it rains, and a `shade` list takes `condition ? program : null` so a row
  that sheds its water carries no pool program at all.

**Neutral default.** A row without the template is unchanged. A lane no world declares reads zero, which is dry. A
select whose sides cost little stays a ternary; the interpreter computes both sides and gives the same values.

**Authored surface.** `rainWet`, the record of the wet look (`roughness`, `specular`, `darken`, `water`, `standing`,
`poolRoughness`, `rings`, `ringSize`, `ringSeconds`, `flux`, `flowStrength`, `cover`, `sides`, `seed`), overridden per row with `with`;
`rainfall`'s `wetSeconds` and `drySeconds`; and `rainfallRunoff`'s bed (`fall`, `relief`, `hollow`, `hollows`,
`channels`), `drains`, `coverTop` and rates (`inflow`, `flow`, `wetSoak`, `drySoak`).

**Reuses.** The shade program compiler and its composition, the world lanes, `cells`, `gradient` and `tilt`; the field
lattice's `flow`, `transform` and `decay` reactions and its paints; the `field` read the placement programs already
had, now carried to the GPU; the presentation manifest and the state mirror, which deliver the row.

**Glass.** The glass stage runs a pane's surface phase and refracts and reflects by the normal it writes, so rain on
glass is the same mechanism: the standard's `beaded` template tilts the pane's normal by drops standing on it (a
cell pattern the pane cuts, so they come in every size) and by runs sliding down its slope on the shading clock.
`rainBeaded(row)` wraps a glass row and `rainBeads` is the look's record. It follows the wetness lane and
`surface.overhead`, so a sheltered pane stays clear.

**The air.** `rainfall(mist: { clear, downpour })` declares `rainfallFog`, eased between the two densities as the
rain gathers and clears, and binds the world's fog density to it. Absent, the template authors no fog.

### Sound

**Mechanisms.** A synthesiser patch sets its voice's filter (`filter`, `filterCutoffMillihertz`,
`filterResonanceThousandths` on `SynthPatchDocument`), which the synth already had and no document could reach.
`audio.mix.render <seconds> <output.wav>` renders the world's synthesized mix to a file through a mixer of its own,
because Linux has no audio endpoint and a sound must be checkable without one. A mixer that joins after a looping
voice's one trigger has gone by is given the loop (`WorldAudioDirector.AttachMixer`), which a device that opened
late also needed.

**Neutral default.** A patch with no filter sounds unfiltered. A world with no speakers is silent.

**Authored surface.** The standard's `rainfall(sound: { hiss, body, patter })` declares three level rows and two
beds heard everywhere: a bright hiss (noise through a band-pass) and a low body (noise through a low-pass), each
following `rainfall`. `rainfallPatter(name, center, radius, inner)` is the drumming under a cover: three voices,
each a dust of scattered strikes (`SynthOscillator.Dust`) rung through a band-pass, at rates that wander apart. The patches are documents under
`worlds/standard/patches/`. The world's own `audio` section sets the listener and the master level.

**Reuses.** `VoiceSynth`'s filter, `WorldAudioDirector`, bed speakers and their state-bound gains, the patch rows.

## Steps

The place stands and each mechanism runs. Streaks fall across the yard, take the lanterns' light, land and splash, and
show through the porch's glass refracted and tinted; nothing falls under the roofs; the open surfaces are wetted, the
runoff stands in the yard's hollows as pools and runs along the gutter to its drains, and the ground under cover stays
dry; the eaves drip; the porch's glass beads; the mist gathers with the rain; the rain hisses everywhere and drums
under the porch. Several of them do not yet read to a viewer (step 8). Each step below is built through to working
before the next.

8. The place's look. The first look-critic round failed every heading on unsettled captures. The second round
   was the lead's own, on settled captures of every fixed view (no second judge: the session dispatches no lanes),
   and found the place reading as a rainy night: a cool dominant palette over which the lanterns, their pools, their
   long reflections and the window are the warm accents; a dark hillside whose crest rolls into a mist that takes the
   deck's light; a mid-dark wet yard whose pools ring with drops and throw crown splashes; dry, matte ground under the
   porch; beads that glint on the glass; coursed masonry darkening at its foot, slated roofs, and the toon treatment
   on every row. What still falls short, most severe first:
   - The rain reads as thin pale streaks at a slant, faint against the dark and brightest against the fogged sky, and
     the porch's drips hang in a line under its edge; but nothing in the air is shadowed, so a lantern behind the hut
     still lights the rain in front of it and the moon lights the drips under the porch
     ([rendering's P22](rendering.md#p22-light-arriving-at-a-point-in-the-air)), and a drip born under a cover has no
     ground to land on ([P24](rendering.md#p24-rain-shelter-along-the-way-the-rain-falls)).
   - The masonry reads as cut blocks rather than rubble, and the cel band hides its relief; the hillside up close is
     one slab with a value breakup.
   - A lantern's pool on the cobbles is small beside its reflection. The engine does what wet ground does: with the
     film dried and the standing water left in place, the lamp lights the cobbles widely, and what takes its pool is
     the runoff standing round each lantern's base, a mirror that returns almost no diffuse at a low view, with the
     film's darkening round it. Its power does not limit it (more than doubling it moved the pool barely), and the cel
     band's edge lies about nine metres out at the lab's threshold. What is left is the lab's: where the yard's
     hollows lie against the lanterns, read from captures of the lantern and cobbles views.
9. The frame bar. The lab's route (`waystation-walk`) misses the Steam Machine's 16.7 ms bar: at the lantern view
   the frame's `views` pass took about 9.5 ms, of which the shade programs' path was about 4.8 ms, because the boot
   unit held every program in one kernel at the 256-register ceiling. Each program now gets its own kernel at the plain
   kernel's 168 registers ([the frame budget](frame-budget.md)'s step 0), and an unquiet reading put `views` at
   7.3 ms; the quiet route reading is owed. The rest is the per-pixel pipeline the frame budget works on: `surface`
   3.0, `resolve` 2.65, `views-filter` 2.1 and the screen reflections 1.7 ms at that view.

## Engine gaps it meets

Each gap the lab met lives with the area that owns it, with its design:

- [Rendering's open packages](rendering.md#open-packages): the reflection pass traces a wetted row's dry pixels, since
  a material's glossiest point is its program's, not the pixel's.
- [P22](rendering.md#p22-light-arriving-at-a-point-in-the-air): particles are not shadowed, and a bounded medium
  takes one light sample at its centre.
- [P23](rendering.md#p23-generated-particles-what-is-left): a full-scale particle light and a diagonal drip line, both
  to read.
- [P24](rendering.md#p24-rain-shelter-along-the-way-the-rain-falls): the ground window holds one static height a
  column about the first view, walks a landing back eight columns and throws a burst as if the surface faced up, and
  no speaker can read the cover over its listener.

---

[Plans](README.md) · [The highland lab](highland.md) · [The water feature](water.md)
