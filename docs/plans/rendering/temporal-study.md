# How three WebGPU projects keep a probe-lit, jittered image stable, against Puck

A research record for the renderer's next lanes. It reads the code of three open
three.js/WebGPU projects and the papers they rest on, compares each technique
they use for a stable image or a cheaper frame with what Puck does, and ranks
the changes worth making in Puck. It changes no code. Like every research
record it loses to the decisions and the code: recheck the code before
scheduling work from it.

## The answer in brief

The WebGPU projects are steadier than Puck in a few places mostly because they
do less, not because they know a trick Puck lacks. Speedball turns its probe
visibility test off by default because it "hurt the look more than leaks
helped"; three.js's probe grid has no visibility at all; and in all three
projects a direct light's shadow, where it has one, comes from an ordinary
shadow map, never from the probes (Speedball's clustered point lights cast
none). Puck's resolve and its probe design are ahead of them on most axes:
exact surface identity instead of depth thresholds, a stationary window that
converges a still pixel to the exact supersampled image, probes whose hits are
traced once and relit without noise, and a probe lookup run once per screen
cell rather than per pixel.

Three gaps matter for the defects the gallery root still shows (the
[temporal packet](../open-items.md#temporal-shimmer-and-cadence-flicker) holds
the still-pose recipe):

1. **The floor patches.** A traced ranged light (a tube, point or spot light
   with shadows) is shadowed by the share of the probes about the surface whose
   centres see the light. That resolves only the probe spacing, and each
   probe's answer is one ray from its centre to one point on the light, so a
   tube partly hidden behind a beam is either wholly seen or wholly hidden by
   each probe. No source uses probes for direct shadows. The change is a real
   shadow ray per screen cell, through the any-hit trace the probes already use.
2. **Edge flicker in motion.** Puck's moving resolve averages light linearly.
   three.js weighs each colour by the inverse of its brightness before blending
   (a blend the TAA literature credits to Lottes and Karis), so one bright sample at a lit edge cannot dominate
   the mean. Puck lacks that weighting. It is a candidate cause of the pillar's
   one-pixel lit edge while walking, to test once the capture names the edge.
3. **A light moving over still pixels.** Puck restarts a still pixel's window
   when a draw the view shows moved, but a light whose own draw is out of view
   (a torch carried just off-screen) can move its pool over still pixels
   without arming the restart. This is read from the code and not yet seen in
   a capture. three.js's temporal denoiser and Speedball both detect a change
   per pixel whatever caused it.

On cost, the sources offer gating and amortisation patterns more than
algorithms, and the views pass's 11.6 ms needs its limiter named before any
change is chosen. The register cut that rematerialises a light phase's cheap
invariants per light, measured on the Steam Deck, shows the shape such a
finding takes.

## What was read

The three projects were read from their raw sources at fixed commits; every
line number below is at these commits.

| Project | Commit | Files read |
|---|---|---|
| [cl0nazepamm/speedball](https://github.com/cl0nazepamm/speedball) ("Speedball GI", DDGI for three.js) | `a9b8e072be` | `README.md`; in its docs folder `ADVANCED.md`, `CHANGELOG.md` and `EMISSIVE_SAMPLING_PLAN.md`; `js/gi_probes.js` (the probe field, about 5,000 lines), `js/gi_irradiance_volume.js` |
| [norio/speedball-gi](https://github.com/norio/speedball-gi) (a Speedball showcase with GTAO, TRAA and bloom) | `8fdacb41cf` | `README.md`; in its src folder `TRAANode.js`, `post_settings.js` and `main.js` |
| [mrdoob/three.js](https://github.com/mrdoob/three.js) (`dev`) | `fef4201859` | `examples/webgpu_lightprobes_sponza.html`, `examples/webgpu_postprocessing_ssgi_ballpool.html`, and the nodes they use: `LightProbeGrid.js`, `LightProbeGridNode.js`, `SSGINode.js`, `DenoiseNode.js` (its `temporalDenoise`), `TRAANode.js`, `TAAUtils.js` |

norio's `TRAANode.js` is an earlier copy of three.js's node with local changes:
it restores the camera through a view offset rather than a projection matrix,
and its flicker reduction is Lottes's max-channel compression alone (its lines
630 to 640). This record cites three.js's current node and notes norio's where
it differs.

The papers and talks, as second opinions on the two techniques:

- Probe lighting and visibility. McGuire, Mara, Nowrouzezahrai and Luebke,
  "Real-Time Global Illumination using Precomputed Light Field Probes", I3D 2017
  (the depth-moment, or Chebyshev, visibility test). Majercik, Guertin,
  Nowrouzezahrai and McGuire, ["Dynamic Diffuse Global Illumination with
  Ray-Traced Irradiance Fields"](https://research.nvidia.com/publication/2019-05_dynamic-diffuse-global-illumination-ray-traced-irradiance-fields),
  JCGT 8(2), 2019 (DDGI). Majercik, Marrs, Spjut and McGuire, ["Scaling
  Probe-Based Real-Time Dynamic Global Illumination for
  Production"](https://arxiv.org/abs/2009.10796), JCGT 10(2), 2021: section 2.3
  (the update, blended at a rate of one minus the hysteresis), 4.1 (the
  self-shadow bias, a blend of the normal and the direction to the camera
  scaled by the probe spacing), 4.2 (a perceptual exponential encoding that
  speeds convergence), 4.3 (lower the hysteresis by 0.15 above a 25% change and
  to zero above 80%, and for "a player-held flashlight turns on", reduce it for
  four frames), 5 (relocation) and 6 (probe states, sleeping).
- Temporal anti-aliasing. Karis, "High Quality Temporal Supersampling",
  SIGGRAPH 2014 Advances in Real-Time Rendering (the YCoCg neighbourhood box;
  the luminance-weighted blend is credited to it and to Lottes). Salvi, ["An Excursion in Temporal
  Supersampling"](https://developer.download.nvidia.com/gameworks/events/GDC2016/msalvi_temporal_supersampling.pdf),
  GDC 2016 (variance clipping: the history is held to the neighbourhood's mean
  within a multiple of its deviation). Pedersen, "Temporal Reprojection
  Anti-Aliasing in INSIDE", GDC 2016, with its code at
  [playdeadgames/temporal](https://github.com/playdeadgames/temporal) (clipping
  toward the box centre, which three.js's `clipAABB` cites). Schied et al.,
  "Spatiotemporal Variance-Guided Filtering", HPG 2017, and NVIDIA's
  [NRD](https://github.com/NVIDIA-RTX/NRD) ReLAX (the history-length and
  anti-lag ideas `DenoiseNode.js` cites at its lines 58 to 60). Jimenez, Wu,
  Pesce and Jarabo, "Practical Realtime Strategies for Accurate Indirect
  Occlusion", SIGGRAPH 2016 (GTAO's rotation and offset schedule, which
  `SSGINode.js` copies at its lines 7 to 9).

Where the sources disagree, the record says so beside the technique. The one
claim checked only second-hand is Karis's exact luminance weight: three.js's
`flickerReduction` (`TAAUtils.js` lines 49 to 62) is read here, and a TU Wien
TAA report attributes the luma weighting to Lottes rather than Karis.

## Technique by technique

Each entry names what a source does, where, what Puck does instead, and a
verdict: Puck **has** it, has a **better** version, or **lacks** it.

### The probes: keeping their light steady

**Blending each update into a history (hysteresis).** Speedball traces fresh
jittered rays every solve and keeps the image steady by blending each texel
toward the new value at a rate the slider sets, 0.6 by default in its "gated"
mode (`gi_probes.js` lines 145 to 153). Its blend is variance-aware: a change
under about 0.75 standard deviations keeps the steady rate, one over 2.5 drops
the hysteresis by 0.3 (lines 2484 to 2515), and a firefly is clamped to six
deviations of the previous variance alone, so one bright tick cannot widen its
own gate (lines 2517 to 2531). DDGI's production paper does the same with fixed
thresholds (section 4.3). *Puck:* a probe's geometry is one hit buffer traced
once per geometry change, 144 fixed directions, and a lighting change re-shades
those same hits (the relight in `passes/sdf-probe-relight-stage.hlsli`; the
contract is in [mesh GI](../../../.claude/skills/rendering/references/mesh-gi.md)).
A relight has no Monte Carlo noise, so it needs no history: it replaces the
probe's light. **Better** for noise. The one thing Puck lacks is a ramp: a
relight lands as a step. Under a held day nothing relights, so this is not a
cause of the shimmer a still pose shows.

**Holding the sampling basis.** Speedball's "gated" mode keeps one ray set and
one emitter sample forever and re-jitters only in "Monte Carlo" mode (its README
lines 55 to 57; `gi_probes.js` lines 3893 to 3915). Its rays are a spherical
Fibonacci set with a Cranley–Patterson rotation (lines 1709 to 1723). *Puck:*
the fixed 144 directions are the gated mode made permanent. **Has** it. The
state-of-the-art audit already notes those fixed directions are behind on
angular resolution ([the audit](../../decisions/rendering.md#what-the-state-of-the-art-audit-found-ahead-and-what-stays-rejected)).

**Bounding the noise one sparse update admits.** Speedball normalises its
hysteresis by each probe's real revisit interval but clamps the exponent at one,
so a probe revisited rarely (a slow machine, a large grid) converges more
slowly instead of flickering more (`gi_probes.js` lines 221 to 237; the
changelog's 0.6.6 entry, lines 346 to 370, records the flicker the unclamped
form caused). It also deleted a global "reactive burst" after a light edit,
because it read as "flicker for a second, then settle" (lines 145 to 150).
*Puck:* not applicable; there is no blend to normalise. The lesson that
carries over is the second one: a global history drop on a lighting change is
visible as a pulse, so any change detection belongs per pixel or per probe.

**Emitters sampled rather than met.** Speedball's changelog (lines 150 to 166)
moved small bright emitters from rays that happen to hit them, which gave
"lattice-lottery spikes", to explicit sampling of the emitter, and its emissive
plan (`EMISSIVE_SAMPLING_PLAN.md` lines 14 and 23) admits the sphere proxy
fails for long strips. *Puck:* emission enters the probes sampled, never met:
the scene build gathers emitting triangles into area-weighted patches, and
every relight adds each patch its centre sees ([mesh GI](../../../.claude/skills/rendering/references/mesh-gi.md),
"Emission enters the volume sampled"). **Better**: Puck reached the same
conclusion and already handles strips as patches along their span.

**Updating whole tiles at once.** Speedball's "high" reflection tier updates
complete tiles together on every probe visit to avoid temporal striping
(Speedball's `ADVANCED.md` line 164). *Puck:* a relight batch commits every record
together after the batch's last job, so every probe of a batch reads the
bounce the volume held before it. **Has** it.

**Budgets, cadence and idle gating.** Speedball caps the rays traced per tick
and round-robins probes past that budget (`gi_probes.js` lines 113 to 126), and
defers structural rebuilds until 200 ms of camera rest (lines 162 to 167).
three.js's probe grid bakes 16 probes a frame into a published grid, one bounce
pass after another (`webgpu_lightprobes_sponza.html` lines 306 to 349).
*Puck:* relights are budgeted by measured ray rate, ordered by age against
each level's bound, weighted toward probes inside a view's frustum, and run off
the frame on the GPU work service. **Better**: priority by staleness and
visibility rather than by turn.

### The probes: reading them at a surface

**The visibility test.** Speedball stores each probe texel's mean and mean
square ray distance and fades a probe by the Chebyshev bound, cubed and floored
at 0.05 (`gi_probes.js` lines 529 to 547), with a self-occlusion tolerance of 8%
of a cell (lines 129 to 136). It ships with that test turned off: "The
Chebyshev term self-occludes on dense/thick geometry and hurt the look more than
leaks helped" (lines 337 to 341). three.js's grid has no visibility test at all:
`LightProbeGridNode.js` interpolates L2 spherical harmonics from a 3D texture
by hardware trilinear filtering. *Puck:* no distance moments. Each probe keeps a
surface map of its first hits, and a receiver is tested against a patch
reconstructed from four reflected angular taps, with joined normals and a local
curvature fit (`sdfMeshProbeDepthVisibility` in
`src/Puck.SdfVm/Assets/Shaders/Sdf/shade/sdf-mesh-irradiance.hlsli`, mirrored by
`SdfMeshProbeDepth.Visibility`). **Better**: it resolves thin walls without the
self-occlusion that made Speedball switch its test off. The finest level's
residue is a soft wedge where a probe stands just behind a furnishing's edge;
the mesh GI reference names it and says only a probe of finite extent would
blend it out.

**The facing weight.** Speedball fades a probe whose hemisphere faces away with
`((dot + 1) / 2)²`, floored at 0.05 (lines 549 to 555); DDGI's production
paper lists a backface weight among the query's terms (section 2.2). *Puck:* a smoothstep over half the spacing along the normal, with a floor
at the finest level only (`SdfMeshIrradianceProbe.BehindShare`). **Has** it, with
the floor restricted to the level that can resolve the receiver's own surface.

**The bias off the surface.** three.js pushes the lookup half a probe spacing
along the normal (`LightProbeGridNode.js` line 139). Speedball pushes 3% of a
cell (`gi_probes.js` line 127). DDGI's production paper blends the normal with
the direction to the camera (section 4.1). *Puck:* 5 cm along the normal
(`SdfMeshIrradianceProbe.NormalBias`), never a share of the spacing, because a
spacing-sized push carries a receiver through a thin wall. **Better**: no leak
from the bias and no camera term.

**A receiver that does not move with the camera.** Speedball splits the
receiver normal: the one that drives the visibility weights must be
camera-invariant, since "the Chebyshev select is a hard boundary, so any
camera-dependent wobble there flickers like z-fighting" (lines 494 to 501 and
843 to 856). *Puck:* the lookup runs once per four-by-four-pixel cell at a
representative chosen by a fixed centre-outward order, and reuses the previous
render's gather wherever it still stands for the receiver
(`src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-probe-lookup-stage.hlsli`).
**Has** it.

**Moving probes out of geometry.** DDGI's production paper moves each probe
through the nearest back face it sees (section 5) and puts probes in sleeping
or off states (section 6). Speedball has both and ships them off, because a
back-face count misreads thin two-sided walls (`gi_probes.js` lines 342 to
344). *Puck:* placement trials move each probe out of geometry before it is
traced, and the relight schedule plays the states' part. **Better**.

**Two grids and the band between them.** Speedball blends a fine grid over a
coarse one across 15% of the fine box (lines 335 to 336 and 820 to 835).
*Puck:* three levels, each finer level handing over across a band of its reach
by smoothstep rather than a hard cut. **Has** it.

**Shadows of direct lights.** None of the three projects shadows a direct
light with probes. Speedball traces a shadow ray from each probe toward a
sample on each emitter's disk and keeps 80% of the previous answer
(`gi_probes.js` lines 2267 to 2305), but that visibility feeds only the probes'
indirect light. The direct light at a pixel is three.js's own, with a shadow
map: the ball pool's mouse light casts one
(`webgpu_postprocessing_ssgi_ballpool.html` line 187). *Puck:* a ranged light
the volume traces (a point, spot, line or face light with its shadows flag) is
shadowed at the pixel by the weight of the gathered probes that see it,
`sdfMeshLightVisibility` (`shade/sdf-mesh-irradiance.hlsli`), times the
surface's ambient occlusion (`sdfLightProbeAnswer` in `shade/sdf-light.hlsli`,
whose comment says the share "resolves only the probes' spacing"). Each
probe's answer is one bit: a ray from its centre to the light's position
(`passes/sdf-probe-relight-stage.hlsli`, the light loop after the radiance
texels), so a tube's whole length is judged at one point. **Lacks** a real
per-pixel shadow for ranged lights; this is the floor patches' most likely
cause and the first ranked change below.

### The screen: temporal anti-aliasing

**The jitter.** three.js cycles 32 Halton (2, 3) offsets (`TRAANode.js` line
549); norio's copy uses one fewer. *Puck:* eight Halton (2, 3) offsets with the
first at the pixel centre (`SdfTemporalHistory.Sample`). **Has** it. Scaling the
period with the upscale ratio is already an open step of
[temporal reconstruction](../rendering.md).

**Holding the history to the neighbourhood.** three.js clips the history toward
the centre of a box of the 3×3 mean plus or minus a multiple of the deviation,
the multiple easing from one at rest to one half in fast motion (`TRAANode.js`
lines 413 to 451 and 508; `clipAABB` in `TAAUtils.js` lines 17 to 36). *Puck:*
the 3×3 YCoCg min/max box narrowed to the mean plus or minus 1.25 deviations,
then a per-component clamp (`sdfResolveVarianceBox` and `sdfClipToBox` in
`src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-resolve.comp.hlsl`). The clamp
rather than a clip toward the centre is deliberate: the comment there explains
that a thin chroma interval would otherwise turn a half-float rounding into a
luminance change. **Has** it. Puck departs from the sources on the shape (they
clip toward the centre, Puck clamps each component) for that stated reason.

**Rejecting history from another surface.** three.js rejects history when the
nearest depth in the 3×3 moved past a threshold of 0.0005, except at depth
edges (`TRAANode.js` lines 476 to 486). `DenoiseNode.js` is stricter: a history
tap must carry the same object id, lie within 2% of the view depth of the
tangent plane and turn its normal less than about 25 degrees (lines 929 to 953).
*Puck:* every 3×3 tap's draw identity, its generation and its tangent-plane
distance along the output ray are matched against what the history surface
recorded (`sdfResolveTemporal`, the receiver match). **Better**: exact identity
from the baked meshes, with no depth threshold to tune.

**How much the current frame counts.** three.js gives the current frame at
least 5%, more as the motion approaches 128 pixels, and more when the motion
has a sub-pixel phase, to fight bilinear blur (`TRAANode.js` lines 494 to 503).
*Puck:* a weighted mean of every sample gathered, its weight capped at one
period (`SDF_HISTORY_WEIGHT_CAP`, eight), with the history read by Catmull-Rom
over sixteen texels (`sdfHistoryAt`). **Has** it, and the sharper history read
removes most of what the sub-pixel correction is for.

**Weighing samples by their brightness.** three.js blends the current and
history colours with weights divided by one plus each one's compressed
luminance, after compressing each colour by its largest channel
(`flickerReduction`, `TAAUtils.js` lines 49 to 62); norio's copy keeps only the
compression and its exact inverse (`TRAANode.js` lines 630 to 640), which its
comment names after Lottes. The effect: at an edge between a bright
and a dark surface, the few bright samples do not pull the pixel's mean toward
them frame after frame as the jitter crosses the edge. *Puck:* the moving path
averages linear light with Gaussian tap weights and the history weight alone
(`sdfResolveTemporal`, the incomplete-window branch). **Lacks** it.

**A still pixel's exact supersample.** No source has this. *Puck:* a pixel
whose footprint stands still keeps a window of eight phases, one per jitter
offset, each replaced in turn, and shows their exact mean: the supersampled
image, with the same bits every frame under steady light (`sdfResolveTemporal`,
and the window's account at the head of `passes/sdf-resolve.comp.hlsl`).
**Better**: the window is what a still pose's low readings rest on. The
lead's latest 17-frame burst at the gallery pose counts 561 pixels whose luma
range exceeds 40 steps, down from 5,028 before the glass window, the
reflection re-aim, the exact window air and the shadow spline landed.

**Letting a lighting change through quickly (anti-lag).** `DenoiseNode.js`
keeps a short "fast" history of four frames beside the long one, and where the
long history leaves the fast one's spread it shortens the long one toward a
restart (lines 984 to 997, after ReLAX). Speedball's per-texel change detector does the same for
probes, and DDGI's production paper lowers hysteresis for "a player-held
flashlight turns on" (section 4.3). *Puck:* a still pixel's window restarts when
a phase changed by more than an eighth of its light or coverage, but only while
the view settles from a change that moved draws (`passGroup.temporalMoved`,
from `SdfTemporalHistory.Moving`). A light that moves while no draw it lights
moves keeps the old window's phases for up to a period. **Lacks** it for light
motion.

**Reflections reprojected by their own motion.** `DenoiseNode.js` moves a
glossy pixel's history to where its reflected hit was, from the hit distance
(lines 905 to 919). *Puck:* the reflection pass reads the preceding frame's
resolved colour at the mirrored hit, prefiltered into levels
(`passes/sdf-world-views-reflections.comp.hlsl`, step zero), and the resolve's
variance box then bounds what the receiver's history carries of it. **Has** it.

### The screen: occlusion

**Noisy occlusion converged over time.** `SSGINode.js` rotates its slices
through six angles and steps its start through four offsets, one per frame
(lines 8 to 9 and 394 to 397), and says plainly that temporal filtering
"requires the usage of TRAANode" and that without it a separate denoise pass is
needed (lines 192 to 197). The ball pool example runs both, the temporal
denoiser and then TRAA (`webgpu_postprocessing_ssgi_ballpool.html` lines 159 to
180). norio's demo runs GTAO at half resolution with temporal filtering and
leaves the accumulation to TRAA (norio's `post_settings.js` lines 17 and 40 to 41).
*Puck:* the surface pass evaluates occlusion and the shadow blocker search on a
reduced-rate cell grid with a 4×4 ordered dither rotated over eight frames
(`sdfMeshPattern` in `passes/sdf-surface-stage.hlsli`), the views filter
averages it over the 4×4 window that holds each of the sixteen patterns once
(`sdfViewsFilter` in `passes/sdf-views-filter.hlsli`), and the resolve's window
integrates the eight rotations. **Has** it: the same structure, plus a spatial
pass the moving image needs because its history is clipped.

### Cost structure

**Where the probe lookup runs.** Speedball gathers eight probes per pixel inside
every lit material, sixteen when two grids overlap, and keeps the gather a loop
rather than unrolled because sixteen inlined taps overflowed WebKit's 8 KB
private-variable budget (`gi_probes.js` lines 602 to 611). three.js reads seven
3D-texture taps per pixel with hardware filtering. *Puck:* one gather per
four-by-four cell in its own lean kernel, reused across renders while the
receiver stands; views reads resolved slots, never a gather
(`passes/sdf-views-probes.hlsli`). **Better**.

**Specialising at build time, not branching at run time.** Speedball fixes its
reflection tier at creation, offers a per-material opt-out that compiles to no
sampling at all, and gates its receiver-normal path by a static per-material
test with "no uniforms, no sliders, no per-frame cost" (Speedball's `ADVANCED.md`
lines 157 to 177; `gi_probes.js` lines 850 to 856). *Puck:* the filter pass bins
tiles into a plain kernel and a shading kernel by whether any pixel runs an
authored program (`passes/sdf-world-views-filter.comp.hlsl`), and authored
programs are specialised per program. **Has** it; the register work below is
the same discipline applied inside the specialised kernel.

**Choosing which lights a pixel walks.** A Speedball pixel walks three.js's
batched lights node, or its Forward+ clusters for many unshadowed point lights,
while the probe trace keeps a fixed arena of 64 lights chosen by power, spot
solid angle and nearness to the volume (Speedball's `ADVANCED.md` lines 192 to
198). *Puck:* each 8×8 tile splits its depth range in two, queries the light
directory per half, culls by reach, photometric cutoff and the tile's probe
occlusion, and keeps every light a pixel could show
(`passes/sdf-views-lights.hlsli`). **Better**: nothing visible is dropped by a cap.

## The ranked changes

Ranked by how directly each removes a defect the owner sees, then by cost. The
costs are estimates from the code's structure; each needs the lead's
measurement, and none was timed here.

### 1. A shadow ray per screen cell for traced ranged lights

*Defect:* the orange floor patches with saw teeth along an edge. A tube light's
visibility at a pixel is a trilinear blend of eight probes' one-bit answers at
two-metre spacing (the finest level), each answer a single ray from the probe's
centre to one point on the tube. Where a beam, a plinth or a frame hides part of
a tube from some probes and not others, the floor shows probe-sized patches,
and the per-probe facing and depth weights give their borders a sawtooth.

*Change:* the probe lookup pass already runs one lane per cell's gather and
already writes, per slot, the traced lights that reach the cell and their
shares (words 15 to 27 of a slot, `passes/sdf-views-probes.hlsli`). Bind the
probe scene there and trace, from the cell's representative, one shadow ray
per traced light in the slot's list through `sdfProbeOccluded`
(`shade/sdf-probe-trace.hlsli`), the any-hit walk the probes use, with its
ray-query variant on hardware that has one. For a line or face light, aim each
render's ray at a point on the light chosen by the jitter phase
(`passGroup.historyFrames`), stratified over the period, so a still view's
window integrates the penumbra exactly over eight renders and a moving view
gets a one-sample estimate that the views filter and the variance box smooth.
Write the result where the probe share sits today; `sdfLightProbeAnswer` then
reads it unchanged. Keep the probes' answer as the fallback for a cell the
budget skips.

*Cost:* rays are cells times traced lights reaching each cell. At 2560 by 1440
with four-pixel cells that is about 230,000 cells, so a few lights per cell is
on the order of a million shadow rays a render. That is an estimate of size, not
of time: the ray-query path on the RTX 4070 decides it. The probe lookup
already reuses a standing receiver's gather from the preceding render
(`passes/sdf-probe-history.hlsli`); the visibility can ride the same reuse while
the receiver and its lights stand, so a still view traces only the cells whose
receiver or light changed. The software walk keeps its traversal stacks in
group memory (`sdfProbeTopStack` and `sdfProbeGeometryStack` in
`shade/sdf-probe-trace.hlsli`), which would weigh on a kernel the views cost
already includes, so the ray-query variant is the 4070's path.

*Risk to the look:* shadows from tubes become sharp where the probes made them
soft and blotchy. Their softness then comes from the authored light (a tube's
length and radius set its penumbra), which is the Authors rule working as
meant. The probe scene holds static opaque geometry only, so a moving body
still casts no tube shadow, as today.

*Cheaper first step, if wanted before the rays:* make each probe's light answer
a fraction rather than a bit, by tracing several stratified points along a line
or face light in the relight and storing the visible share in the light word's
spare bits. It stays at probe spacing, but removes the all-or-nothing tube
judgement that draws the saw teeth.

*Check:* at a patch, `world.probe <x> <y> <z> 0 1 0` lists the corners and
their light bits; authoring the tube untraced (shadows off) for one run must
remove the patches if this is their cause. After the change, the
`view.override` pose that shows the patches, held still, shows a continuous
tube shadow, and a 17-frame burst while walking past it shows no patch edges.

### 2. Brightness-weighted blending in the moving resolve

*Defect:* edges between a strongly lit and a dark surface flicker while the
camera moves; the pillar's one-pixel lit oval edge while walking is a
candidate. In linear light, the bright samples of an edge dominate each frame's
mean wherever the jitter puts them, and the history, clipped to the
neighbourhood, follows.

*Change:* in `sdfResolveTemporal`'s path for a pixel without a complete window,
weigh each 3×3 tap and the history by one over one plus its luminance in
display terms (exposed, not at the stored light scale), as three.js's
`flickerReduction` does, and keep the gathered-weight count unweighted. Leave
the stationary window alone: it must stay the exact mean of its phases. The
resolve would need the view's exposure, which it does not read today.

*Cost:* a few instructions a tap and no memory traffic.

*Risk to the look:* a small bright highlight in motion reads slightly dimmer,
since the weighting biases the mean toward the dark side; that is the trade
every engine using it accepts. A still pixel is unchanged.

*Check:* the 17-frame presented burst while walking the pillar route, before
and after, on the same build otherwise: the luma-range counts of the pillar's
region fall, and a still burst at the glass pose is unchanged.

Run the pillar capture first. If it shows a shading discontinuity (a cone, a
cutoff or a shadow edge that is hard in the shading itself), no resolve change
fixes it and the cause is fixed where it is computed. The hand torch's cone is
authored soft (`worlds/standard/flashlight.puck`: 20 degrees outer, 9 inner), so
the cone alone should not draw a one-pixel edge.

### 3. Restart a still pixel's window when a light that reaches it moves

*Defect:* a light moving over a still view (the companion's torch while the
player stands, an animated lamp) leaves a fading copy of where it was for up to
eight renders, because the window replaces one phase a render and the
phase-change restart is armed only by moved draws.

*Change:* arm the same per-pixel test (`sdfResolvePhaseChanged`) when a light in
the view's list moved or changed its output since the last render, not only
when a draw moved, through the same settling count `SdfTemporalHistory.Moving`
keeps. The test stays per pixel, so only pixels whose light changed restart,
which is what Speedball's change detector and ReLAX's anti-lag do and what
Speedball learned a global drop gets wrong.

*Cost:* one more condition on the host and none per pixel beyond today's.

*Risk to the look:* an authored flickering light keeps its pixels restarting,
so they show one phase rather than eight; that is correct for a light that
changes every render.

*To confirm first:* whether the defect exists. When the light's own draw is in
the view and moves (the companion holding the torch), that draw's motion
already arms the restart; the gap is a light whose draw is out of view or does
not move while its light does. This is read from the code
(`SdfTemporalHistory` counts only draws the view shows), not seen in a capture.

*Check:* the companion lab (`worlds/debug/labs/companion.puck`), torch on,
player still, the companion turning just outside the frame so only its pool
shows: a presented burst shows the pool moving without a trailing copy.

### 4. Name the views limiter, then cut its live registers

*Defect:* views costs 11.6 ms of a 26 ms frame on the 4070 at the gallery
pose, and the views filter 3.1 ms (the lead's reading, which this record did
not repeat).

*Change:* first a GPU capture of `views-shade` and `views-filter` at the
gallery pose that names the limiter: occupancy, memory, or the light walk's
instruction count. The light phase's register cut showed the likely shape:
carrying 20 invariant values across the light walk held views at 256 registers
and four waves on the Deck, and recomputing them per light took views to 168
registers and six waves; the binned `views-shade` kernel the gallery runs still
sits at 256 and the glass kernel spills (the figures are that change's commit
message, read from `puck shaders specialize`'s `light-carried` report and the
compiled kernels' statistics). The same cut pays on the
4070 only if its compiler also lands on an occupancy step, which the capture
shows. For the filter pass, the capture should split its three jobs (the edge
search, the occlusion and shadow average, and the tile light lists with their
traced-light shares) before any is moved. Speedball's experience
(`gi_probes.js` lines 602 to 611) is the same lesson from the other side: keep
one tap's state live, not sixteen.

*Cost:* a capture, then a change sized by what it names.

*Risk to the look:* none for a register cut that recomputes the same
expressions.

*Check:* register and wave counts from `puck shaders specialize --compile` and
the capture, which are load-independent, then `world.gpu-timing` in the lead's
quiet window.

### 5. Ramp a probe's relight instead of stepping it

*Defect:* none measured yet. Under a moving sun or a switched lamp, probes
relit in different batches change in steps, which can show as cell-sized
pulses while the sweep passes.

*Change:* when a relight lands, blend the published light toward the new value
over a few renders, with the ramp skipped on a lighting jump
(`Lighting.Jump` already marks one), as DDGI's production paper lowers its
hysteresis on a large change.

*Cost:* small, in the publish step. *Risk:* a lamp switched on reaches full
brightness a few renders later. *Check:* only worth building if a burst during
a day cycle shows the pulses.

## What Puck can do that they cannot

These combine what Puck alone has with the techniques above.

**Certify visibility instead of tracing it.** `SdfFieldEvaluator.TryCertifiedLineOfSight`
proves a segment clear from the field's distance bounds, today with callers only
in tests. A cell and a tube light span a region, not a segment, so this needs a
region form of the proof that does not exist yet: an interval evaluation of the
field over the hull between a views tile's receivers and the tube, proving the
whole tile clear or wholly blocked. With it, the first ranked change would trace
rays only where the proof fails, at the penumbra and the occluders' edges, and
the same proof would certify a probe's light answer during the relight.
This is the illumination plan's
[visibility brick cache](../illumination.md#after-the-gpu-trace)
asked of one more consumer.

**The stationary window as an exact integrator.** No source holds a fixed set
of samples exactly: their histories are exponential and clipped, so a still
pixel keeps drifting with its newest samples. Puck's window holds eight phases
exactly and shows their mean. Any per-pixel estimate stratified over the jitter
period (a tube's sample point, an occlusion rotation, an area light's sample)
settles in a still view to its eight-sample stratified answer within eight
renders and then holds it bit for bit, with no denoiser. Ranked change 1 leans on this, and every future stochastic term
should be stratified over the period rather than randomised.

**Exact surfaces for every reuse test.** The resolve matches history by draw
identity and tangent plane, where three.js uses depth thresholds. The same
exactness can guard the probe lookup's visibility reuse in change 1 and the
views filter's average, so no reuse ever crosses an object boundary that a
depth threshold would miss.

**Penumbrae from the field's distance.** A sphere-traced shadow ray through a
signed distance field gives its penumbra from the closest approach along the
ray at no extra cost. The frame walks no field today, by decision, so this
waits on the brick cache above; when that exists, a tube's soft shadow can come
from one ray rather than eight stratified ones.

---

[Rendering](../rendering.md) · [Illumination](../illumination.md) · [The state-of-the-art audit](../../decisions/rendering.md#what-the-state-of-the-art-audit-found-ahead-and-what-stays-rejected) · [Plans](../README.md)
