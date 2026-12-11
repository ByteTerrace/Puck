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
  Puck generates: a particle whose motion has a closed form stores nothing ([the design](#design)).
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

Each mechanism the lab needed has its home. The decisions are the weather decision's
([particles, shelter and coatings](../decisions/engine-design.md#weather-is-a-regions-composition-of-generic-pieces));
[the handbook](../rendering/sdf/handbook/frame-rendering.md#the-sky-once-and-a-composite-last) describes the particle
kernel, its births and the shelter layer; the rain recipe is `worlds/standard/rainfall.puck`
([the standard library](../reference/standard-library.md#rainfallpuck): `rainfall`, `rainfallDrips`, `wetted`,
`pooled`, `beaded`, `rainfallRunoff`); and [the audio reference](../reference/audio.md) holds the patch filter, the
offline mix render and the feeds that follow the listener's shelter.

## Steps

The place stands and each mechanism runs. Streaks fall across the yard, take the lanterns' light, land and splash, and
show through the porch's glass refracted and tinted; nothing falls under the roofs; the open surfaces are wetted, the
runoff stands in the yard's hollows as pools and runs along the gutter to its drains, and the ground under cover stays
dry; the eaves drip; the porch's glass beads; the mist gathers with the rain; the rain hisses in the open, quieter
under the porch, where it drums. Several of them do not yet read to a viewer (step 8). Each step below is built through to working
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
     ([rendering's P22](rendering.md#p22-light-arriving-at-a-point-in-the-air)).
   - The masonry reads as cut blocks rather than rubble, and the cel band hides its relief; the hillside up close is
     one slab with a value breakup.
   - A lantern's pool on the cobbles is small beside its reflection. The engine does what wet ground does: with the
     film dried and the standing water left in place, the lamp lights the cobbles widely, and what takes its pool is
     the runoff standing round each lantern's base, a mirror that returns almost no diffuse at a low view, with the
     film's darkening round it. Its power does not limit it (more than doubling it moved the pool barely), and the cel
     band's edge lies about nine metres out at the lab's threshold. What is left is the lab's: where the yard's
     hollows lie against the lanterns, read from captures of the lantern and cobbles views.
9. The frame bar. The lab's route (`waystation-walk`) misses the Steam Machine's 16.7 ms bar on the GPU; the frame
   thread is well inside it. Each shade program has its own kernel at the plain kernel's registers
   ([the frame budget](frame-budget.md)'s step 0), so what is left is the per-pixel pipeline the frame budget works
   on: `views` first, then `surface`, `views-filter`, the screen reflections, `resolve` and `composite`. The route's
   reading carries no verdict yet: its close is unsettled because the probe lighting falls behind its age bound while
   the viewer walks (`moving-geometry-behind`) and has not caught up three seconds after the walk ends. *Check:* a
   quiet route reading settled at both ends, its frames inside the bar.

## Engine gaps it meets

Each gap the lab met lives with the area that owns it, with its design:

- [Rendering's open packages](rendering.md#open-packages): the reflection pass traces a wetted row's dry pixels, since
  a material's glossiest point is its program's, not the pixel's.
- [P22](rendering.md#p22-light-arriving-at-a-point-in-the-air): particles are not shadowed, and a bounded medium
  takes one light sample at its centre.
- [P23](rendering.md#p23-generated-particles-what-is-left): a full-scale particle light and a diagonal drip line, both
  to read.

---

[Plans](README.md) · [The highland lab](highland.md) · [The water feature](water.md)
