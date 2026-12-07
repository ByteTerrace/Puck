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
| A shelter map built from the baked meshes | No streak, splash or wetness under the roof, the porch and the overhanging rock. |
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
  the lattice's image nearest its camera, so two views see the same particle in the same place. A particle stops
  where the emitter's shelter map says the way is blocked.
- **An impact** is born where a fill's particle meets the shelter map, at the moment it does, and flies ballistically
  for its life.
- **A source** is born inside an authored box at a steady rate and falls under its gravity until its life ends or the
  shelter map stops it.

Particles are drawn by a compute kernel (`passes/sdf-particles.comp.hlsl`), one invocation a particle, which the
composite's recorder dispatches beside the form bands' motes. A particle is a streak along the path it covers in the
emitter's exposure time, or a point. The kernel walks the streak a texel at a time and adds its light to the
composite's particle light, the half-resolution fixed-point buffer the motes already write, which the composite adds
before the exposure, outside the temporal history, so the bloom spreads it. Each particle is lit by the sky's radiance
overhead, by the air's directional lights and by the point lights of the light grid's cell that holds it, by an
authored share and phase. A step behind the surface the composite composes at its pixel is dropped.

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
`seed`. The other births add `birth`, `rate`, `gravity`, `life` and `shelter`. A frame draws at most
`SdfParticleEmitter.MaxParticles` particles a view; an emitter past its share keeps its density in a smaller cell.
The quality tiers do not set that budget yet.

**Reuses.** The form bands' motes are the same idea for a surface dissolving: this kernel writes their light buffer
and takes their place in the composite's recorder, and they become a birth kind of it (step 7). The frame's sampled
table carries the emitters; the sky interface's sets bind what the kernel reads; the light grid, the air's lights
(`sdfAirBodies`) and the sky's environment light them with the air's own phase function (`sdfAirPhase`); the surface
transport gives the opaque distance.

**Why compute, not a blended draw.** A graphics pass can only replace its target (`ShaderPipelineBlend.Additive` is
refused, and neither backend's pipeline description carries a blend). The motes already add light through a
fixed-point buffer with `InterlockedAdd`, so a second route to the same sum would be a second system. The price is
the buffer's grid: half the output's, so a streak is at least two output pixels wide and soft.

### The shelter map

**Problem.** Nothing answers "is this point open along a direction", which particles, coatings and sound all ask.

**Proposal.** `render.shelters` is a list of named maps. A map is an orthographic depth image of the baked meshes
over a world box, seen along its direction, drawn by the shadow machinery's pipelines and redrawn when the geometry in
its box changes. Readers: a particle emitter names the map its particles stop at; a shading program reads
`shelter("name", position, radius)`, the share of the disc about the point that is open; the audio director reads the
same answer at the listener from the presentation's query field.

**Neutral default.** No maps; `shelter(...)` reads one (open) for a name the world does not declare.

**Authored surface.** `render.shelters[]`: `name`, `direction`, `center`, `halfExtents`, `texels`.

**Reuses.** The cascades' depth pipelines and vertex stage, their caster selection, and the mesh landing's change
notice. It is not a light's cascade: no light owns it, and it follows no camera.

### Coatings

**Problem.** The weather decision routes wetness and puddles into a material's shading program through lanes,
parameters and fields. A presentation shade program cannot read a field today (`field(...)` is refused there), and
the screen-space reflections decide which surfaces reflect from the palette row, not from what the program wrote.

**Proposal.**

- A shading program reads a state lattice row at a world position: `field("row", position)` works in presentation as
  it does in scatter's spatial programs. The frame's sampled table carries the rows a program names.
- The reflection pass reads the gloss the surface phase wrote, so a coated surface reflects.
- The recipe is `.puck`: the standard's `wet` shade template composes over any material. It darkens the albedo by an
  authored porosity, lowers the roughness, raises the specular toward water's, and where the puddle field stands above
  the surface it levels the normal and draws hashed rings.

**Neutral default.** A program that reads no field and no shelter is unchanged. `field(...)` of an undeclared row
reads zero.

**Authored surface.** The shade template's parameters (`wetness`, `porosity`, `darkening`, `gloss`, `puddle`,
`rings`), each a lane, a field or a literal.

**Reuses.** The shade program compiler and its composition (`SdfShadeComposition`), the frame's sampled table, the
world lanes, the hydrology lattice's `flow` reaction for where water stands.

### Sound

**Problem.** A synthesiser patch has a noise oscillator and the mixer has a state-variable filter, but a patch
document cannot set the filter. No verb renders the world's mix to a file, and Linux has no audio endpoint, so nothing
can be heard or checked on this machine.

**Proposal.** A patch document sets its filter (mode, cutoff, resonance). `audio.render` renders the world's mix for
a span of ticks to a WAV file. A speaker's gain binds to state and to a shelter map's open share at the listener. The
recipe (a hiss bed, a drumming layer near glass, a drip layer) is the standard's.

**Neutral default.** A patch with no filter is bypassed, as today.

**Reuses.** `VoiceSynth`'s filter, `WorldAudioDirector`, bindable gains.

## Steps

The place stands and the fill birth draws: streaks fall across the yard and take the lanterns' light. Each step
below is built through to working before the next. Until the first, rain falls through the roof and the porch.

1. The shelter map; fills stop at it; the impact birth. Splashes land, and nothing falls under the roof.
2. Fields in shading programs, the shelter read, the reflection gate, and the `wet` template. The yard is wet and
   puddled, and dry under cover.
3. The source birth, and the drainage lattice. Eaves drip and the gutter runs.
4. The glass layer for beads and runs; particles through glass.
5. The atmosphere bound to the rain's intensity.
6. Sound: the patch filter, the mix's render verb, the recipe.
7. The motes become a birth kind of the particle kernel, and the mote pass is deleted.
8. The place's look: the hillside's form, far ridges, the gutter and its drain.
9. The lab's test world, its benchmark route, the frame bar read under the quiet lease, and the look critic.

## Engine gaps it meets

- **The base frame is over the bar before any rain.** At the lab's overview on the Steam Machine (RADV, 1920×1080,
  highest quality, in-process authority) the queue is busy about 20 ms a frame (partial, shared machine, no verdict):
  `views` 7.0, `surface` 3.2, `resolve` 2.9, `views-filter` 2.3, `composite` 1.3, `views-probes` 1.0. This is the
  per-pixel pipeline [the frame budget](frame-budget.md) works on; the lab adds a night with five point lights and a
  glass roof to its cases. The rain's own share is small: 61,440 particles add about 0.5 ms to `composite`.
- **Particles are not shadowed.** A lantern behind the hut still lights the rain in front of it, and the moon lights
  rain under cover. The sky interface binds no shadow cascades.
- **The particle light's grid is half the output's.** A streak thinner than two output pixels draws two wide.
- **The quality tiers set no particle budget.**

---

[Plans](README.md) · [The highland lab](highland.md) · [The water feature](water.md)
