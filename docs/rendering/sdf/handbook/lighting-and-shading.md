# Lighting and shading

After the mesh pass rasterizes a surface hit, the shading epilogue turns its
position, material id and normal into a lit pixel. Puck interpolates the baked
mesh's normal, estimates soft shadow penumbrae from cascades, and treats
diegetic screens as both pictures and lights.
Runtime switches let a user isolate these terms for measurement or restyle the
frame.

An authored light's `bounce` is a finite nonnegative gain for its diffuse
contribution to indirect transport. It defaults to one and accepts the same
state bindings and section keys as the light's weight. Zero keeps the direct
light while removing its indirect source. Rim highlights and attenuation-only
lights have no diffuse source to scale. The packed light record retains its
48-byte stride; its last word holds this gain.

## The epilogue reads the visibility record

The mesh pass ([SDF frame rendering](frame-rendering.md)) answers one question
per pixel: *which baked triangle is nearest?* Everything in this chapter runs
**after** it. The surface pass writes each pixel's visibility record from the
mesh target: the ray parameter, the identity, the material, the triangle, the
draw's frame slot, the normal (the mesh's vertex normals interpolated, carried
to world space by the draw's inverse-transpose normal matrix, or the face
normal), a screen-space ambient occlusion and the cascade shadows of the stable
slots. The views pass computes materials and lighting from the record, read
once as a surface sample (`sdfLightStage` in `passes/sdf-light-stage.hlsli`).
No shading pass queries the field: the bake is the one GPU walk of the program,
and its gradients are the mesh's normals
([gradients and normals](../reference/gradients-and-normals.md)).

## Soft shadows: cascades and a penumbra filter

The slotted directional lights hold shadow roles by what they emit
(`SdfLights.RoleSlot`): the brightest the primary role, the next the secondary,
and a light that emits nothing holds none. `SdfMeshShadowCascades` is one
indexed set of entries, each a light camera for a role: two orthographic
cascades along the primary role's light (the key) and one along the
secondary's, which the cascade passes draw every mesh into
([the shadow cascades](frame-rendering.md#the-shadow-cascades)). The surface
pass answers each role with a percentage-closer soft shadow from the first of
its entries holding the point: a blocker search over a rotated disk finds the
nearest occluder inside the light's cone over the point, the gap to it times
the light's authored penumbra half-slope (the tangent of its `angularRadius`;
zero, a point source, when it authors none) sizes the penumbra, and a filter of
that width, never under one texel, answers. Beside it the pass writes the
cascades' coverage of the point, which falls to zero across a band one widest
filter wide at the edge of the role's outermost entry. Views takes the probes'
record of the light (`sdfLightVisibility`) wherever the coverage is below one,
so a point past every cascade, a surface on glass and a view with no cascade
all ask the probes, and no receiver reads as lit because no map reached it. Both disks turn and space their
taps by the pixel's cell of the same 4×4 tile the ambient occlusion uses, and
views averages each light's visibility over the same plane-aware 4×4 window
(`sdfViewsFilter`), so a penumbra carries no per-pixel grain with or without
temporal reconstruction ([ambient occlusion](#ambient-occlusion-screen-space-obscurance)).
The window's shadow average also leaves out a neighbour whose normal turns more
than 60 degrees from the pixel's, because the surface pass leaves full
visibility on a side the light's response does not reach, which it does not
query: averaged across the crease where a wall meets the ceiling, it would light
a band along the wall's top.

The surface pass queries a light wherever its diffuse response is non-zero. For
a plain material that is the side facing the light; a wrapped material
(`wrap`, `max((n·l + wrap) / (1 + wrap), 0)`) takes light past the terminator
until the cosine reaches `-wrap`, so the pass reads the material's wrap
(`sdfMaterialShadowDemand`) and queries that side too: an unqueried slot decodes as
fully visible, which would light a skin's far side with the sun under a roof. Past the
terminator the receiver's own lit side stands in front of it toward the light,
so each shadow cascade holds two layers: its depth, the first face the light
meets, and its exit layer, the first face where the light leaves a solid. A
triangle facing the light compares against the depth; one turned from it
compares against the exit layer, where its own face is the first exit unless
another solid stands in front of its body. The exit layer draws a draw that
encloses a solid (`SdfMeshDraw.EnclosesSolid`: a baked mesh, or an authored
mesh whose triangles close a volume, unclipped and unmirrored) with its faces
toward the light culled, and every other draw (an authored sheet, a body
clipped at a portal's glass, a mirrored draw) whole, as a thin caster. The
wrap's light survives on a body in the open however thin or thick it is, and a
roof, a wall or a single sheet farther off still shadows it; a thin caster's
own wrapped side is shadowed by its own lit side.

A material's shade program runs in views, after the passes that must already
know what it can write. The host bounds the program's straight form over
intervals (`SdfShadeProgram.Bound`, each op's rule from `SdfShadeIntervals`,
the table the placement tier's bounds use) and hands each pass an envelope: the
surface pass queries by the most wrap and normal tilt any program can write
(`SdfShadeDemand`), and the reflection pass and the rate survey read the
glossiest point a material's row and program can produce (`SdfShadeGloss`, the
row's vector 23, or a view's own table where the view or a world default binds
another program, `sdfMaterialEnvelope`). The reflection pass traces at that
point's lobe, and views takes the traced share in the ratio of the lobe the
program wrote to the traced one (`sdfViewsScreenAt`). The envelope is the
program's, not the pixel's: a row whose program can write a mirror anywhere
traces at the mirror's lobe everywhere.
`world.debug-view shadow` shows the key light's visibility as its light walk
answers it (`sdfDebugKeyShadow`): grey on a side facing the light, the share the
probes answer past the cascades tinted amber, violet on a side past the
terminator whose wrapped response the exit layer lights (a wall's own room
face reads visible there, since the light leaves the wall through it), and
dark blue on a side the surface pass left unqueried, whose answer is zero. Read
a white wall as lit only when it is grey, not violet or blue. The ambient term
still fills shadowed regions, so shadows read soft and colored, never black.

A wide filter on a single receiver depth shadows the receiver by its own
surface: a floor seen at a slant from the light lies nearer the light on one
side of the disk, and a curved receiver such as a shin curls toward it. Each tap
therefore compares against the receiver's own plane, extended to that tap's
texel centre from the hit triangle's normal (`sdfMeshShadowTexelTerm`); the triangle
is what the cascade holds, while the smoothed shading normal tilts away from it
across an edge the bake rounded. A filter tap sees the light when no caster
stands in front of that plane by 2.5 texels per texel it lies aside, so the
foot of a wall facing the light does not darken the floor before it. A receiver
nearly edge-on to the light takes more clearance, the slope its plane's
extrapolation leaves out, but never more depth than the allowance and that
extrapolation's own slope rise across the filter's widest reach
(`sdfMeshShadowCleared`), so a grazing cheek or helmet rim stays under a roof
metres above it; it hides
the light when its caster also lies inside the light's penumbra cone over the
receiver point itself; and a tap whose caster lies outside that cone says
nothing about the point and takes no part in the average. The cone is measured
from the point rather than the extended plane, which runs on past the corner
where a wall meets the slab over it, and the penumbra is sized by the
harmonic mean of the blockers' gaps, a blocker in the cone weighing sixteen
times one outside it, rather than their plain mean: under a soft sun, a slab's
top seen through a window beside higher floors would otherwise widen the
filter past the slab's own cone and light the wall under it.

The plane and the clearance stand for the receiver's own surface as the light
sees it, so they hold only while the light sees that surface at the receiver.
A receiver whose own texels hold a caster in front of its plane by more than
the clearance grants within a texel and a half lies under a separate surface:
a wall under its ceiling, a floor under its roof. Carried out to a tap, its
plane would run up through that surface, and the clearance would excuse the
surface as the receiver's own, lighting a closed room's walls in streaks
however thick its ceiling. Such a receiver keeps neither, and its taps compare
against its own depth (`sdfMeshShadowMeasurePlane`). The share it keeps eases
out over a second such allowance and is read bilinearly over the four texels
about it, so it moves continuously with the receiver, and the block bounds,
the blocker search and the filter all read the same receiver.

Each light reads its own visibility from its K lane. A directional outside the
slots is unshadowed, scaled by the surface's ambient occlusion. During a
handoff, an outgoing light with cascade visibility `v` reads
`1 - (1 - v) * (1 - progress)`, scaling its own occlusion deficit, and the
incoming light, which holds no cascade until it takes the slot, lights
unshadowed. Neither radiance is crossfaded.

A cascade covers only the slice of the view's frustum it was fitted to and the
mesh draws inside its light camera's box, so an occluder outside it casts
nothing into frame, and a body thinner than a cascade texel can miss its own
shadow. The shadow tier sets the cascades' texels (2048 a side at `high`, 1024
at `medium`, 512 at `low`): the filter's widths are counted in texels, so a
lower tier casts softer, blunter shadows over the same reach.

## Indirect light controls

World boots at `render.indirect.tier`, Medium when absent; `off` and `high` are
explicit authored choices. `world.indirect` moves the live tier and `world.save`
retains it. The shared `quality.puck` presets select Medium for Low and Medium
and High for High. A preset's `indirect` member overrides that mapping; applying
a preset does not change the source gains or receiver controls. The tier sizes
the irradiance volume (below), which measures at every tier: its probes are what
occlude the traced point and spot lights, the reflected sky and, in a view with
no cascade, the sun, so no tier can do without them. Off measures the Medium
volume and applies none of its light (`SdfFrameBlock` writes the `apply`
intensity zero), and views add the authored fill in its place: turning indirect
light off only ever darkens a surface.

`render.indirect.bounces` zero switches reflected bounce off; any other value (or
none) leaves it on, and bounce converges over successive relights of the
volume rather than stopping at a fixed depth.

`SdfFrame.IndirectSources` carries one category mask. Its bits follow the five
categories: direct 1, feedback 2, emission 4, sky 8 and screens 16; the default
enables all five. World authors control `render.indirect.sources` with
`lights`, `emission`, `screens`, `sky` and `feedback`. Each is a bindable gain
in [0, 1], default one, using the ordinary scalar bindings and clock keys; an
explicit zero disables its category. A gain applies once where its source
enters the trace; feedback scales each reflected bounce. A gain or mask edit
retraces the volume's probes over the same scene.

`render.indirect.apply` holds bindable `intensity`, `tint` and `contact`, all
defaulting to one or white. These receiver-only values change no traced light.
Tint and intensity scale indirect diffuse after its source fold; contact blends
existing AO from no attenuation at zero to full attenuation at one. Enabled
physical Sky replaces harmonic ambient; disabling that source retains harmonic
ambient. Direct lighting, reflections, fog and the material's own emission are
independent. A material's `bleed` tints the light it sends into the volume, and
its `receive` scales the light it takes from it.

## Screen emission

Screen radiance comes from the acquired GPU image. The residency's environment
producer reduces each admitted image into one pixel-weighted whole-image mean,
summed over a fixed 4×4 grid of cells in source-pixel order, which supplies the
analytic room glow at the view's own surface. Same-world camera feeds emit zero;
independent sources and other-world views, a portal's window among them, can
emit. Missing and excluded images write zero records, and so does an image with
no known publication yet, such as a nested portal level whose glass is out of
view and has never rendered: it never holds the other screens' records. Every
actual image load and every written record is counted. The 512-byte residency
buffer, one record per screen slot, is shared by all views.

A display's light reaches as far as a point light of its intensity at its peak
luminance would (its face's area times the luminance a picture value of one
shows at, sized by `SdfPhotometry.RangeOf` at the world's brightest exposure),
and is eased to exactly zero there (`sdfLightWindow`); its mean is held at that
peak. A view past every changed screen's range keeps its shading standing while
the screens play.

An opening (a window or portal onto another place) casts no direct light. It
shows light that came from elsewhere, so it lights the room the way light through
a window does: softly, through the irradiance volume. Its face is one emitting
patch of the volume (`SdfWorldTables.OpeningLights`, sampled like a scene's
emitting patch). Its radiance is its picture's mean, read back from the
reduction as it completes. The volume recaptures only when that mean crosses a
line of the authored `render.indirect.lightingGrid.openings` grid, so a live view
relights the probes at the volume's rate and the lighting settles while the view
plays. No view's light walk visits an opening, so its cost doesn't grow with the
number of portals in view. A crisper spill from an opening would be an authored
parameter on that opening, never an engine default.

Worlds that show each other light each other through ordinary frame feedback:
each reduction reads the image the other world last completed, so the glow
settles over a few frames and follows a moving scene, and nothing holds a frame
for it. A capture sees the same lighting the display shows. Own-world cameras
remain outside lighting feedback. An authored zero screen-source gain stays
excluded.

## The mesh path's irradiance volume

The frame walks no field ([the bake](frame-rendering.md#the-bake)). Its
indirect light is an irradiance volume baked on the CPU from the
meshes the frame already draws (`SdfMeshIrradiance`, one per residency), because
worlds are mostly static and their evaluation belongs at edit time rather than
in the frame.

- **Probes.** A probe sits at the centre of a world cell: 1 m apart in a
  48×16×48 window at High, 2 m apart in a
  32×12×32 window at Medium, each probe 144 rays. Two coarser levels nest
  about it at every tier (`SdfMeshIrradiance.LevelsOf`): a middle level of
  32×24×32 cells, spaced 4 m on every axis unless the world authors otherwise
  (`render.indirect.window.middleSpacing`), and a 32×12×32 window of 32 m cells
  reaching 1,024 m. The standard spaces the middle level 4 m × 2 m × 4 m, a
  128 m × 48 m × 128 m window whose 2 m vertical spacing stands a probe plane in
  every storey 2.4 m or taller. Each level's window centres on the cameras of every view
  the residency renders when they fit in its middle, and on the first view's
  alone when they do not; the finest leads that view's gaze by the share of its
  width the world authors (`render.indirect.window.lookAhead`, a quarter in the
  standard, none by default). Every window is toroidal: a cell's probe lives in the slot its
  coordinates name modulo the window's size, keyed by the cell, so a camera move
  rewrites only the slots of the cells it brings in, and views reject a slot
  holding another cell's probe.
- **The trace.** `SdfMeshIrradianceScene` gathers every opaque static mesh draw
  into a bounding volume hierarchy on the thread pool. While the bake still
  lands opaque static groups (`SdfMeshPathBake.IrradiancePending`), the scene is
  built from those landed so far once the previous scene's trace has finished,
  at most every few seconds, so the volume and the camera sample answer during a cold
  bake; a lockstep frame waits for the whole bake. Dynamic groups, glass and
  diagnostic slices do not enter that scene. A probe's measurement is a hit
  buffer, one closest hit per octahedral texel at full reach, traced once per
  geometry; its light is a relight of those hits under the frame's lighting.
  Probes are worked on the pool, untraced ones first (finest level and nearest
  the camera first), then those whose lighting is oldest. A probe stores two
  ambient cubes, one value per axis direction: the share of cosine-weighted sky
  its misses see, and the cosine-weighted mean radiance the static geometry
  sends it, and which static point and spot lights its centre sees, one bit a
  record of the lights table. A hit's radiance is each directional light under
  a traced shadow ray and each static point or spot light under its windowed
  falloff, cone and a traced shadow ray, each scaled by its `bounce`, and the
  light it reflects from the probes about it, its sky included, which is the
  Feedback source; that bounce converges over successive relights. Emission
  is no hit's: an emitting surface the scene traces is gathered into patches
  of about half a probe spacing (`SdfMeshIrradianceScene.Emitters`), and each
  probe adds every patch in range that its centre sees, as a Lambertian face
  of the area the patch shows it, so a bulb far smaller than a probe ray still
  lights the floor and walls about it. The sources mask and gains of `render.indirect.sources`
  apply as described above. A probe
  stands at its cell's centre unless its own trace finds it inside geometry
  (more than a quarter of its rays meet back faces) or a ray meets a surface
  within `SdfMeshIrradianceProbe.Clearance` (0.1 m): then it moves to the first
  clear point of a fixed set of trials in its cell, judged by each trial's own
  trace, the point pushed past the nearest surface first and then a lattice
  nearest the centre (`PlaceBatch`), so the point is a deterministic clear one,
  not always the nearest. A lattice trial the centre's ray toward it finds
  inside a solid, behind a surface the centre sees or within the clearance of
  either is skipped untraced (`SdfMeshProbeDepth.OpenToward`). It carries the offset in
  its record, and every read (direction, distance, depth tests) uses where it
  stands while its trilinear share stays the cell's. A probe no point of its
  cell frees (its rays mostly meet back faces wherever they start) is invalid and
  never read; its share goes to the corners that answer. `world.probe <x> <y>
  <z> [<nx> <ny> <nz>]` reads the eight probes about a point: where each stands,
  its inside share, validity, cubes and the terms of its weight.
  The published volume holds each probe's own measured sky and radiance cubes;
  neighbours never supply its sky or radiance. Sky, surface radiance and the
  surface map come from the same hits, sharing one quadrature (each texel
  weighted by its solid angle) across cells so a uniform field gains no lattice
  noise. Each probe stores a 12×12 octahedral first-hit surface map, one word
  per texel: ray distance and compact normal, the hits within the receiver
  support radius. Negative distances mark misses to that radius.
- **A probe lights receivers its surface samples support.** Four reflected
  angular taps reconstruct compatible local patches and test the signed gap from
  their surfaces. This keeps flat and curved receivers visible, including grazing angles,
  where interpolating radial distances incorrectly shadowed it. Misses never
  inflate a blocker. Blocked angular coverage closes smoothly; a minority hit
  tap cannot extend a finite block over the opening. At the finest level, once a
  tap blocks, a tap whose ray never got past that blocker's surface (the ground
  outside a wall, in front of its base, or a ray running clear past the wall's
  end) counts neither way: only taps that saw past the blocker share the
  coverage with it. There are no whole-sphere
  lattice-ray planes, front/back fallback or neighbour separation vetoes.
  Gather multiplies visibility by trilinear share and a smooth distance fade from
  zero on/behind the receiver's tangent plane to one half the cell's extent along
  the normal in front (half the spacing for a cube). A squared
  cosine concentrated near-floor probes into repeated spots. Normal bias is 5 cm;
  surface fade is 2 cm, independent of spacing.
  Support ends at 1.5 cell diagonals plus normal bias, while sky still traces to
  lighting reach. Subtexel geometry remains a sampling limit. Blocked taps close
  by one rule at every level: taps on solids only as a majority, taps on sheets
  at almost any share (from zero, complete at an eighth). A coarse level's trace
  marks a hit a sheet when the scene holds no solid thicker than 2 m behind it:
  a slab or a wall, a partition with another room beyond, which a tap metres
  wide must not see through. A hill's near bulge, which such a tap aliases in
  front of the slope it sees, reads as a solid. The finest level marks none: its
  half-metre taps resolve slabs, and a minority tap of theirs on a railing lies
  beside the receiver's segment.
- **Every surface reads a level, in the share its probes measured.** A
  receiver's stages run finest first: each finer level whose boundary probes'
  support reaches it past their window, the level whose window holds it (the
  coarsest past every window), the same probes past their measured reach,
  blocked only by the surfaces they measured, and the finest level's boundary
  probes the same way. A coarser level never answers inside a finer window: at
  that distance its angular support is metres wide and would see through a thin
  wall a finer probe measured. The first stage that answers is chosen in its
  share, its weight over the same eight probes' weight before visibility; the
  rest comes from the next stage over other probes, so a single corner measured
  across a slab never stands for a whole receiver, and only the last stage that
  answers is normalized to what remains. A surface the camera sees never reads
  the absence of a measurement as black, while a wall a probe saw still hides
  what lies behind it. A finer level answering past its window eases its share
  out over the outer half of its reach. A traced static light's visibility
  scales with the share read within measured reach, and so does the sun's in a
  view that draws no shadow cascade (a session or screen camera, or
  `world.shadows off`): each probe records whether its own ray toward the sun is
  clear. Probes behind the receiver's plane keep a small
  share at the finest level alone; a coarser level's depth test cannot resolve
  the receiver's own wall.
  `SdfMeshProbeTrace` and `shade/sdf-mesh-irradiance.hlsli` hold the
  exact CPU/HLSL rule and record. `world.probe` marks changing or pending
  publication reads unsettled, naming the GPU and live windows separately.
- **Reading it.** The views passes (`shade/sdf-mesh-irradiance.hlsli`) gather
  the eight probes about the shaded point once (`sdfMeshProbesAt`): the probe
  lookup pass gathers once a cell of a few pixels, and again for each pixel of the
  cell whose receiver does not match, and views reads the gather its pixel's
  record names (`passes/sdf-views-probes.hlsli`). The lookup resolves every
  gather its history serves itself and lists the rest, which its second kernel
  (`sdf-world-views-probe-gathers`) gathers and resolves a job a lane, so the
  gather's registers bind only the lanes that gather.
  The receiver is pushed 5 cm along its normal, weighted trilinearly, by how far each lies in front of the
  surface and by its depth visibility. The sky term is each probe's sky-light
  cube, which the relight integrates from the rays that missed every surface,
  each carrying the sky's radiance about its own direction, so a window low in
  a wall passes the horizon's light rather than the hemisphere's mean, and a
  sky change relights without a retrace; the reflected term adds as stored. The sum replaces the harmonic sky ambient and
  the authored fill, under the `apply` intensity, tint and contact. A static
  point or spot light's visibility at the surface is the share of those probes
  whose centre sees it (`sdfMeshLightVisibility`), which scales its direct
  term, so a fixture lights nothing through the slab under it; an anchored
  light is never traced and goes unoccluded. Past the coarsest window, the
  lookup clamps to its boundary probes while their depth tests still use the
  pushed receiver position. They extend only the light their visibility
  supports; the volume boundary adds no sky. A surface no published probe
  answers, every surface until a level first publishes and those past every
  published probe just after a camera cut, is lit by the volume's camera sample
  at the view's camera, taken the moment the view arrives, as one probe: the sky
  over the share it sees open and its mean luminance over the rest, for its
  indirect light and its reflection, with its traced lights unoccluded. It reads
  neither black nor lit by the unoccluded sky, and agrees with the exposure the
  same sample sets; the authored fill stays the indirect-off look alone. `world.debug-view
  indirect` shows the volume's light alone. A window's view and a sky layer's
  view of another world read that world's own volume, at the tier its
  `render.indirect` authors, so its meter, fixtures and bounce are its own.
- **What an edit costs.** Probes are cached by cell, so a static world traces
  each cell once per scene, and a lighting change relights the cached hits. A
  camera returning to a place reads the probes still in its level's cache and
  its device hit slots; one whose slot another cell took since, or whose hits
  the device evicted, is traced again. The scene is two-level: each distinct geometry (a
  mesh's positions and indices) holds its own hierarchy in the mesh's frame,
  and a top hierarchy indexes each draw's subtrees of at most 1,024 triangles,
  carrying the draw's transform and material base. A change of the static
  draws builds the scene from the one it replaces, so only geometry new to it
  builds (a moved, recoloured or renumbered draw builds none, and geometry a
  change set aside, such as a light switch's other slab, is kept for the next
  scene up to 8 million triangles), and retraces only the probes the added or
  removed draws reach: their placement region, or a ray before its recorded
  hit. The rest keep their hits and are relit. `world.counters sdf.mesh-gi`
  counts the builds, the geometry each built and reused, and the probes traced
  and relit. A change of a directional light, a static point or spot light, the
  gains, the sources, the sky or what the static scene's materials reflect and
  emit traces nothing: it relights the cached hits under the frame's budget
  (`render.indirect.budget`: probes relit and traced a frame, and the lighting
  age past which the volume prints `[sdf.mesh-gi] behind`), so a day's moving
  sun keeps the relight cycling over the window and overload lengthens the
  lighting's age, never the frame. `world.budget` prints each level's ages and
  `debt-due=`, the time until the earliest owed relight leaves its bound. The part of each probe's light the point and spot lights and the
  emitting patches send is kept while they hold still, so a moving sun relights only the
  directional light and the bounce. `render.indirect.lightingGrid` optionally
  snaps indirect captures: `directionDegrees` steps directional azimuth and
  elevation; `radiance` is a fractional step per colour channel's power-of-two
  range for directional radiometry and the sky radiance each probe ray carries. Each zero or absent step
  leaves that component continuous. The standard chooses its precision in
  `worlds/standard/quality.puck`. Within a grid cell, a moving sun reuses the
  capture; crossing a boundary relights under the new values. Converged frames
  still drain from no bounce, and compare sky values exactly, so their light
  depends on their own frame rather than earlier captures. Direct lights stay
  continuous. A body's palette coming or going, which no
  probe ray meets, relights nothing (`SdfMeshIrradianceScene.Materials` names
  the ids the key reads). Old probes keep drawing, and remain available to the
  camera sample and viewers, until their replacement lands. A layout change clears the
  staging volume, but the GPU keeps its previous table and coordinates until
  every slot in the new window has a first measurement; a moving window follows
  the same rule, and the thread pool refills its slots from the cache, so a
  window that jumps far costs the frame nothing. The window follows the first
  view's camera, and holds where it stood while another residency renders that
  view (`SdfViewSnapshot.Elsewhere`: its seat crossed into another world), so a
  crossing neither moves nor retraces the world it left. Unwritten cells never become an open-sky fallback. Before the
  initial scene supplies a volume, indirect light has no measured value.
  `puck mesh scene --world <file>` times the
  scene over a world's stored static meshes on the CPU: a full build, one
  sweep of a High window, and the update for one draw's new geometry, a move
  and a return. On the debug world a full build takes
  seconds and a one-draw change a small fraction of that, so the scene is
  updated incrementally rather than rebuilt. A change of a static point or spot light (a
  switch's power) relights the probes, since their bounce and visibility bits
  carry it; an anchored light's move relights nothing.
- **Limits.** Moving bodies receive the volume's light and cast none into it.
  Anchored lights and screens contribute no bounced light. The sky's bounced
  share is captured when a generation of probes traces, so drifting clouds
  change only the direct sky term. Leaks are held back by the back-face weight,
  the inside-geometry test and the read's preference for the probes in front
  of a surface (a probe more than a tenth of a cell behind its plane, past the
  wall or slab it belongs to, answers only where none lies in front); there is
  no per-probe visibility of the surfaces it lights, so a probe across an
  opening still sees both rooms. A fixture's occlusion has the probe spacing's
  resolution: a wall, a slab or a doorway resolves, a plinth's shadow does not.
- **Reflections.** A surface with a specular response reflects the
  lighting-visible sky about its mirror direction, blurred toward the sky's
  irradiance as the roughness widens the lobe, under the lobe's directional
  albedo (`sdfMaterialEnvironmentBrdf`, which keeps a rough dielectric near its
  `specular` at every angle); with the volume on, only as far as the probes
  about it see the sky open that way, and the light the surfaces about them
  send back where they do not (`sdfMeshReflection`), so a room reflects its
  walls rather than the sky outside it. The same directional albedo is the
  share of the arriving light the specular layer returns, so the diffuse terms
  (the lights', the volume's and the authored fill) take only the rest
  (`sdfLightStage`): a surface reflects no more light than it receives, and a
  material with a high `specular` reads as a glossy coat over a dimmer base
  rather than a full diffuse surface with a bright veil laid over it.
- **Exposure.** The volume is also the automatic exposure's meter: the
  luminance the probes about a view's camera see along their six axes, weighted
  toward where the camera looks. A scene ray from the camera to each probe
  excludes probes across a wall or slab. If no probe answers, the same tracer
  samples at the camera without writing that sample into the volume
  ([photometric units](#photometric-units-and-exposure)).

## Ambient occlusion: screen-space obscurance

The surface pass estimates occlusion from the mesh target alone
(`sdfMeshAmbient` in `passes/sdf-surface-stage.hlsli`), within 0.75 metres or a
quarter of the hit's distance, whichever is smaller. Eight taps fall on a
golden-angle spiral over the disk that radius projects to on screen. Each tap
rebuilds the surface point its own pixel's ray reached and occludes by the
cosine of that point's elevation above the hit's tangent plane, past a small
bias and a lift of two pixel footprints, fading to nothing at the radius. A
point on the hit's own plane therefore never occludes it, however the disk falls
on the pixel grid, and a surface farther than the radius in front casts no halo.

The estimate is decorrelated per pixel and filtered. Each pixel turns and
spaces its taps by its cell of a 4×4 ordered-dither tile (`sdfMeshPattern`),
and a temporal view moves every pixel two cells along the tile at each sample of
its period, stepping the pattern within the tile's strata by the sample index.
Views (`sdfViewsFilter` in `passes/sdf-views-filter.hlsli`) averages the 4×4 window
around each pixel, which holds all sixteen patterns once in every sample,
keeping only neighbors on the pixel's tangent plane, so no screen-locked pattern
survives on an open surface with temporal reconstruction off. Beside a crease or
a silhouette the window keeps only part of the tile; a converged temporal view
still averages eight rotations an eighth of a turn apart at every pixel there,
so the part's bias leaves no staircase along the edge. `world.debug-view ao`
shows the result.

Two rules give it its shape. It multiplies into **ambient light only, never
direct**—folding occlusion into the whole lighting equation causes ghosting;
the sun stays governed by the soft shadow above. And it sees only what the
camera sees: an occluder off screen or hidden behind a nearer surface occludes
nothing. The analytic occluders below fill that gap for the creations that cast
them.

## Analytic occlusion: proxy spheres, capsules and boxes

A creation that carries an `occlusion` (`WorldPrototype.Occlusion`) stands for
itself as one analytic solid, an `SdfOccluder`: a sphere, a capsule along its
long axis, or its box, fitted to the box its shapes fill at rest
(`SdfOccluder.Fit`, `WorldCreationOccluders.LocalOf`). A body wearing it casts
its kit's collider instead wherever that is one sphere, capsule or box
(`WorldCreationOccluders.BodyLocalOf`): the rest box counts a shape no box holds
(a flare, a twist, a sweep) by its cull sphere, which for a character stands far
wider than the body and reaches under its feet. Every placement showing
the creation and every body wearing it as a look carries the solid at its scale,
posed each frame from the anchor the frame draws it at (`WorldAnchorPoses`), so
a rigid body, a walking character and a moving placement move their occluders
through the same poses their meshes ride. An authored `render.lighting` occluder
row is a sphere of the same table. The frame carries up to
`SdfOccluders.MaxOccluders` of them, the nearest the presentation's first view
when more stand.

An occluder does two things, both in the views and glass passes and both
presentation float:

- It takes its share of the **ambient, indirect and reflected environment
  light** of the surfaces about it: the cosine-weighted share of the hemisphere
  it covers (`sdfOccludersAmbient` in `frame/sdf-occluders.hlsli`). A sphere's
  share is its form factor, Quilez's sphere occlusion with Lagarde and de
  Rousiers' horizon clip; a capsule's is the sphere's at the axis point nearest
  the surface; a box's sums Lambert's polygon formula over the faces the surface
  sees (Quilez's box occlusion, unclipped by the horizon), each face taken
  across its plane over a band of the receiver's pixel footprint, so a receiver
  lying in a face's plane (a floor under a box that rests on it) reads half that
  face wherever its hit lands. It multiplies the screen-space estimate in those
  terms only, never a light's visibility.
- It casts a **soft shadow toward each ranged light**: a point or spot light, a
  tube (toward the segment's nearest point), a screen and an emitter face
  (toward the face's centre, as a disc of its area). The shadow is the light's
  visible share across the solid's silhouette, smoothstepped over a penumbra
  whose half width grows with the distance along the ray from the surface by the
  wider of the light's half slope and the occluder's `Softness`
  (`sdfOccludersShadow`; Quilez's sphere and capsule soft shadows, a box's least
  distance along the ray found by a golden-section search). It multiplies the
  light's visibility in `sdfLightInputs`, so the default response and an
  authored light phase both read it. **A directional light is never touched**:
  its cascades shadow it.

The ambient term is eased to exactly zero at the occluder's `Reach` from its
centre, by the window a point light's falloff takes (`sdfLightWindow`). The
shadow reaches as far as its light does, and is exactly zero wherever the
segment from the surface to the light passes the occluder's bounding sphere by
the penumbra or more, so it falls only inside the hull of the light and that
sphere grown by the penumbra (`sdfOccluderShadowsBox`). The culling is the
lights' own on those two rules: each view's pass block carries a mask of the
occluders whose sphere of reach its frustum may see, or whose shadow toward a
ranged light the view shades (a point, spot, line or face light) may fall where
it sees (`SdfLightSelection.SelectOccluders`, `SdfWorldTables.ViewLightsOf`);
each views tile, once its walk stands (the probes' answer included), narrows it
to those whose sphere meets one of the tile's two boxes or whose shadow toward
one of the cluster's listed lights can (`sdfOccluderReachesLight` in `sdfClusterNarrowOccluders`,
the occluder mask of `SdfLightList`, written into the shade bins for a binned
view); and glass narrows it the same way by its tile's box
(`sdfGlassTileLights`). Per pixel, a light whose segment passes an occluder's
bounding sphere by the widest penumbra or more skips that occluder's gap search,
since its share is one there. A view whose mask is empty
reads no occluder record, and a view stands while every occluder its mask keeps
stands (their records fold into its lighting inputs).

A body's own surfaces take nothing from its own occluder: its record names the
slots its stamp rides (`SdfOccluder.OwnSlot`, `OwnSlots`), and a surface whose
frame slot lies among them skips it. A static creation's surfaces are not
excluded; its box, which is its rest bound, darkens none of its own faces, while
a fitted sphere or capsule darkens the faces it holds a little.

The values are the author's: `strength` and `shadow` (shares of the light,
default one and the strength), `reach` (past the solid's bounding sphere, default
that sphere's radius), `softness` (default zero, a point light's hard edge) and
`shape` (`Auto`, `Sphere`, `Capsule`, `Box`, the solid fitted to the rest box,
which a body casting its collider does not read). With no `occlusion` a creation
casts nothing. The standard package's `bodyOcclusion` and `propOcclusion`
(`worlds/standard/occlusion.puck`) are the values its walker, its citizens and
the debug world's characters and props cast with.

`world.occluders` reads what the presentation's residency last packed: the
count, and for each occluder who cast it (`SdfOccluders.SourceOf`: the body, the
placement and the creation it shows, or the authored row), its solid, centre,
radius or half axes, reach, strengths, softness, the slots of the body it
skips, and whether the first view's mask keeps it. One body casts one record;
two records of one body stack their shares, so a count above what stands in the
scene is the first thing to look for when a shade reads too dark.

## Every light answers through one interface

The views pass lights a surface by walking one list of lights, the lights table,
by the set bits of one mask: the frame's own lights (directional, point and
spot, line, rim, in authored order), then a face light for every resident screen
slot, a screen showing a source and an emitter face alike
(`SdfLightKind.Face`, packed by the residency's tables after the screens' slots
settle, `SdfWorldTables.Lights`). So screens and emitter faces are culled,
occluded and counted by the same masks, tests and probe answer as every other
light, and no second list exists for them. An occluder row's place in the table lights
nothing; its sphere is an analytic occluder
([above](#analytic-occlusion-proxy-spheres-capsules-and-boxes)). Each is one
`SdfLightSource`, and one function, `sdfLightResponse` in
`shade/sdf-light.hlsli`, answers what it adds at the surface: a diffuse term
that joins the radiance the material shade lights by, a specular lobe (a
directional's or a point's own, scaled by its illuminance), a rim brighten, and
a factor on reflected light (an authored light phase's attenuation). The stage sums each kind of term over the walk and adds each total
once, so the order the terms combine in is the walk's. No other kernel source
branches on a light's kind, so a new kind is one branch of that function.

A point or spot light falls off as the windowed inverse square
`saturate(1 − (d/r)⁴)² / max(d, 5 cm)²` (`sdfPointReach`), exactly zero at its
range `r`, and a spot's cone multiplies it by
`saturate(dot(−l, SpotAxis) + SpotOffset)²`; a static one (its record's
`Shadows`, `SdfLight.IsTraced`) is scaled by the irradiance volume's visibility
of it at the surface. The range is where the light shows
1/256 of display white on a white surface at the world's darkest exposure
(`SdfPhotometry.RangeOf`). Each view's pass block carries masks of the table's
lights it shades (`SdfLightSelection.SelectView`, `SdfViewLights`), its
directional lights and those of every other kind apart: a light whose sphere of
range the view's frustum cannot see, or whose light stays under the view's
cutoff wherever the frustum reaches, changes none of its pixels and is left out,
so a pixel walking its view's selection visits each light of each side once and
none the view leaves out, and a view pays only for the lights near what it
shows. The masks hold the table's first 128 lights; a pixel visits every light
past them, testing its kind. A view walking its selection still narrows its
analytic occluders to each 8×8 tile, to those whose ambient sphere or shadow
toward one of its ranged lights reaches the box of the tile's hit points
(`sdfViewsNarrowSelectionOccluders`), and a binned view's filter pass resolves
each tile's share of up to eight of the selection's traced lights once
(`sdfViewsStoreSelectionShares`), which its pixels read in place of their
probe slots' lists. A view whose table holds more than
`SdfViewsTiledLights` lights builds a narrower list for each 8×8 tile
(`sdfViewsTileLights` in `passes/sdf-views-lights.hlsli`): it bounds the tile's hit points by two boxes,
the hits nearer than the middle of the tile's depth range and the rest, and keeps
a light whose sphere of range meets a box and, for a spot, whose cone meets the
sphere about it. A face is kept where a box reaches in front of it within its
range and its reduced luminance, times its own cosine toward the box, reaches
the cutoff there. The cutoff is the greater of the view's (a share of display
white) and a floor of the light the surface already receives: a ranged light
fades out under `SdfPhotometry.ReceivedShare` of the indirect light at the pixel
(`sdfLightCutoffNits`, `sdfLightReceivedFloor`), so in a lit room a panel or a
marquee lights the wall beside it and not the far side of the room, and a tile
holds every light to a floor no greater than any of its pixels'
([the decision](../../../decisions/rendering.md#a-pixel-walks-the-lights-that-reach-it-and-that-its-probes-see)). Of the lights
the irradiance volume traces (a static point, spot, line or face light; a face
is traced for its visibility alone and bounces nothing), a tile keeps only those
the probes about one of its shaded pixels see, read from the probe lookup's
records: a traced light adds nothing where its share of the probes is zero,
under the default response and an authored light phase alike, so a room's
pixels walk the fixtures, screens and emitter faces that light the room and not
those whose range crosses its walls. A pixel then walks only the lights that can
reach its tile, and `gpu.lights.visited` and `gpu.lights.faces` count its visits.
The views stage walks a wave's lists one run at a time (`SdfLightVisits` in
`shade/sdf-light.hlsli`): every lane of a view walking its selection shares one
list, and a binned tile's near and far lists lie in one pool run, which a visit
walks once while each lane takes its own list's entries, so the walk's position
and the light records it reads are the wave's rather than each lane's.
A binned
view's filter pass decides each tile's masks and writes them into the shade
bins, where its views kernels read them
([the decision](../../../decisions/rendering.md#a-pixel-walks-the-lights-that-reach-it-and-that-its-probes-see)).

## Photometric units and exposure

The frame shades luminance in nits. A light record carries its illuminance (a
directional's lux) or its luminous intensity (a point's or spot's candela) over
π, so an albedo ρ under an illuminance E shows ρE/π; an emissive material's
`emissive`, a sky layer's `luminance` and a display's `luminance` are nits; the
irradiance volume traces and stores nits. Each view's composite multiplies its
output by its exposure, the multiplier `1 / (1.2 · 2^EV100)` per nit
(`SdfPhotometry.ExposureOf`), before its display pass tones and encodes it. `render.exposure` holds
`EV100` fixed or adapts it. An automatic exposure meters the view's own image:
the composite bins each output pixel's luminance, at the view's whole exposure,
into a log histogram weighted toward the centre by `center`
(`passes/sdf-composite.comp.hlsl`), its recorder reads the histogram back once
the frame completes (`SdfSkyRecorder`), and `SdfExposure.Meter` averages it
between the `low` and `high` percentiles into a scene luminance `L`. The
exposure aims for `log2(L · 100 / 12.5)` less the compensation within the
bounds, holds while the reading stays within `band` stops of the one it settled
on, and otherwise eases there over the adaptation time of presentation time
(`SdfViewExposures`). After a camera cut it holds until a reading rendered after
the cut lands, then follows it at the authored rate. The first reading with
fresh camera lighting replaces the target from fallback lighting.
A frame with no metered pixel (a debug view)
supplies no reading, and the exposure holds, using the authored EV only before
the first reading.
The view's camera sample of the volume (`SdfMeshIrradiance.TrySampleCamera`)
gives the air about the camera its open sky and lights a surface no probe
answers. A camera with no visible lattice probe traces a hit buffer of its own,
cached by camera cell and geometry with storage bounded by the view count, and
relights it from that origin when the lighting changes or the volume settles;
movement within the cell reuses it only across an unblocked segment from its
actual origin, and never at a cut, whose sample is taken where the camera
stands. The `camera-traces` counter under `world.counters sdf.mesh-gi` stays
constant on steady reads, and `camera-relights` counts the relights. On a device
the sample is the device meter's answer, and until the device first answers (it
needs the volume's scene uploaded, seconds into a boot), or for a view that holds
no sample yet, the camera's own trace on the built scene, so a view's open sky is
known from the scene's build on. The sample reads the probes about the camera as
the views read them, whatever lighting epoch each was relit under, so a lighting
jump changes it as the probes' relights land. An unavailable scene or a camera
inside opaque geometry supplies no sample, and the sample's light and air hold
their previous values, across a camera cut too, until the device answers the
cut; the view then eases to the answer at the exposure's rate. The air never
assumes the open sky: before a view's first sample its sky visibility is zero and
the fog and haze in-scatter no sky. Only then does a surface no probe answers
read the open sky, which lights a closed room as daylight.
An automatic exposure's `local` share then adapts each
surface on its own in the views stage (`sdfLightStage`): the illumination
arriving at the surface, the lights' diffuse terms and the volume's indirect
light, is read against the image meter's held and eased reading taken as a scene of
`SdfExposure.LocalReflectance` albedo, and the surface's exposure moves that
share of the way from the view's toward the one that illumination would meter,
within `SdfExposure.LocalRange` stops, before the curvature and grid terms, so
a dark paint under the same light stays dark. The composite scales a display-referred view's sky share so
the sky's brightest texel (`skyPeakLuminance`, which the volume's lighting
measures over its environment map) reaches display white
(`SdfExposure.SkyPeakTarget`) rather than clipping; a view a window shows
leaves its sky to the viewer. The pass block carries the meter's reading
(`meterLuminance`), the share (`localAdaptation`) and the sky's peak
(`skyPeakLuminance`).
`world.exposure` echoes the authored exposure and each view's `EV100`, multiplier,
meter reading, the `EV100` it aims for, whether the band is `holding` or
`following`, its `source` (`image`, `held` with no new reading, `cut` awaiting
one rendered after a cut, `initial` before any) and its camera sample's source
(`camera=probes`, `camera-trace`, `held` or `none`, with `wait=` naming what a
`held` or `none` sample waits for). A view onto another world through a window, or a sky layer's
view, publishes its luminance raised by its own exposure to the authored window share
(`SdfViewSnapshot.Unexposed`, the pass block's `exposeShare`,
`SdfViewSnapshot.WindowAdaptation`, neutral 0, standard 0.75 on `screens[].source.windowAdaptation`), and the view looking through it applies the
rest of its own to the opening, so the window shows the world beyond at an
exposure between the two. A seat's preview tint and an unbound screen's glass
are display-referred: they apply to the exposed colour. The editor grid is
display-referred too, drawn by the composite once the picture is exposed
(`sdfGridOver`). The curvature terms apply
to the exposed colour too, at the strength of the surface's exposed
illumination against a white surface lit as the meter aims for
(`SdfExposure.ReferenceWhiteOf(localReflectance)` from `render.exposure.localReflectance`,
neutral 0.18, standard 0.4): the ridge
light and the ink colour scale by it, so a lit room keeps its edge highlights
and ink while a dim room's edges stay as dim as its walls. The lit
images store half floats, so a view holds its luminance below
`SdfPhotometry.LuminanceCeiling`.

## Glass

A palette slot's `glass` (`SdfGlass`) turns its shapes into a transmitting
surface the glass pass shades after the opaque image
([glass after the opaque image](frame-rendering.md#glass-after-the-opaque-image)).
Its vocabulary is the slot's own: `color` is the tint, the colour light takes
on through `depth` of the glass, `roughness` the frost, and `ior` the index of
refraction, which bends the read of the image behind and sets the Fresnel
reflectance (`((ior − 1) / (ior + 1))²`, 0.04 for window glass). The glass
pass lights the surface with the sky's environment map in the mirror direction
and every directional and point light's GGX highlight through that reflectance,
unshadowed; it reads none of the opaque epilogue's terms, no occlusion, no
cascade, no irradiance volume, no paint, no weathering and no flow. A glass
shape in an opaque group (a pooled creation's mixed `group`, which the
document validator refuses) shades as an opaque surface with the tint as its
albedo.

## Flow

A palette slot's `flow` moves its shading along an authored velocity. The light stage runs it after the weathering
(`sdfApplyFlow`): two layers of the weathering's lattice noise, half a cycle
apart, advect along the velocity's part that runs along the surface and
cross-fade so neither restart shows, revealing an authored surface over the
flow's coverage and tilting the shading normal by the pattern's slope, so
the lights, the probes' reflection and the specular all see the moving
normal. The phase is the pass block's `flowClock`, which the host integrates
from the presented tick and writes only for a program that carries a flow,
so a settled capture holds still and a still world's views keep standing.
Authoring and frames are in
[`CreationCanonicalizer`](../../../../src/Puck.World.Authoring/Authoring/CreationCanonicalizer.cs).

### Flow bend

A creation used as a mesh template can opt in with `behavior.flowBend`.
For example, `flowBend { slot: 0, height: 0.33, distance: 0.18 }` uses the
world-space `flow` in palette slot 0. Heights and maximum offset are in
creation units. Points at or below the root stay planted, and the bend rises
smoothly to full weight at the reference height. Omit the bend or use a zero
distance for a rigid copy.

Each frame, the pose kernel samples the selected flow once at every
opted-in copy's root, and stores the copy's lean (its sideways reach) in the
posed vertices. Every raster, shadow and resolve stage then reads that lean
and bends the copy's vertices by it, so nothing samples the flow per vertex.
The selected flow material reveals by the same root sample, so a gust lights
a whole tuft as it leans. Any other world-space flow on the copy runs its own
pattern. Paints and weathering follow the copy's rest shape, so they stay on
the surface as it bends.

A flow tick moves the bent copies inside the box that holds them all. Only
the shadow rectangles and the views whose culls keep that box are redrawn
for it.
`lane` multiplies the signed velocity, `coverageLane` scales the bend strength
and tint coverage, `yawLane` turns the world velocity about +Y in radians,
and `scaleLane` multiplies the pattern frequency. Bind these world render
lanes to state to change the flow live. Picking follows the rendered
surface and contact follows the creation's rest geometry.

The [meadow lab](../../../../worlds/debug/labs/scatter-flow.puck) uses the
standard grass and flowers with one authored flow and four live controls.

## Screen lights and the CRT material

A diegetic screen is the most distinctive light source in the engine, because
each screen is *both a picture and a light*.

As a **picture**, a bound screen is emissive: it is its own light source, like a
real display, so no scene lighting dims or tints it. A picture value of one
shows at the screen's peak luminance (`WorldScreen.Luminance`, nits; a window
onto another world shows that world's own luminance), taken toward display
white by the share of the eye's adaptation the screen follows
(`WorldScreen.Adaptation`, `sdfEmissionAdaptationGain`): at one the picture
reads the same under every exposure, by day and by night. The light it casts
follows the same share (`sdfFaceLight`, and the face's range sized by
`SdfPhotometry.AdaptedLuminance` at the world's brightest exposure), so it
keeps its proportion to the picture, and a face's reach in a views tile does
not grow as the night's exposure rises. An emissive material's
`emissiveAdaptation` is the same mechanism for a display drawn as glowing
glass (the standard's console and game-station glass), so every display
surface follows one rule. The view's screen
fidelity eases that to the value the exposure leaves as the picture itself. Its pixels are the
source's image, drawn from the screen's published mapping (the layout, any letterbox and the crop) and,
by default, shown untreated, filling the screen's authored face. A screen whose row names a screen
material (`WorldScreen.Material`, an id in the document's `screenMaterials`; a placement face's
`material` the same) draws its picture, still filling the face, through the display treatment that
material authors: soft cosine scanlines between the source's rows, red, green and blue subpixel stripes
one triad a source column, a vignette, a rim glint at grazing angles, and a soft rounded edge. The
scanlines and the stripes fade out as a source row or column shrinks toward two pixels, so they never
alias against the pixel grid. The standard's `crt` material (`worlds/standard/skin.puck`) is a flat
square tube, a hint of CRT, not a heavy filter. The face kind reaches the kernels in the mapping record's
state row (`SdfScreenFace`: an opening or a display) and the treatment in its two treatment rows
(`SdfScreenTreatment`). A view's screen fidelity (`SdfViewSnapshot.ScreenFidelity`, 0 to 1) scales
every term of the treatment away and turns its soft edge into a hard picture edge, and clears the atmosphere and the tone map from the view, so a seat that
has framed the screen it engaged sees its pixels exactly as the source holds them; every other view
carries 0.

As a **light**, every bound screen is a colored area light illuminating the
room, one of the lights the views pass walks. Its position and orientation come from the screen-surface table; its
color is the per-frame average luminance of what it's displaying—so a screen showing a
green field spills green onto the wall beside it. A face of luminance L and area
A casts `E = L · A · cos / (d² + A/π)` on a surface facing it, the exact
on-axis illuminance of a disc of that area. A `dot(screenNormal, −L)` gate
enforces "light through the glass": a screen only lights what sits in front of
its face, never behind it. A static screen is occluded as a static fixture is:
the irradiance volume traces its centre's visibility from each probe, so its
glow stops at the walls of its room, takes the surface's ambient occlusion, and
a tile whose probes do not see it never walks it. A screen a surface transform
carries is not traced and lights through walls within its range, as a moving
lamp does. A screen's light reaches no probe: it bounces nothing.

## Shading switches

### Cel shading

Cel shading is a style per material, not one look per world, and it is a
shade program. The banding is the standard package's `cel`
(`worlds/standard/shading.puck`): its light phase bands each light and its
compose phase gathers the result, so no engine code bands anything. The ink is
the program's ink phase, the standard's `ink` laid over the band
([ink](#ink)). Beside the program a material carries a style mark, `styled`,
which says only that it is styled. `celMaterial(base, style)` in
`worlds/standard/styles.puck` writes all three onto a palette row, so one row
bands and inks while its neighbours keep theirs, and one scene mixes cel-styled
creations with continuous ones (the gallery's `shape-cel` and `shape-cel-hard`
exhibits on level 3). `celHatched` adds the ink's strokes in the shade, and
`celPaint` is the band with no line. The styles (`celStyle`, `celHardStyle`)
are data there: the program's values (`threshold`, `softness`, `shadowTint`,
`specularSize`, `combined`, `restore`, `bleed`, `form`) and an `ink` record
(`standardInk`, `worlds/standard/ink.puck`). `celMaterial` composes
the programs after the row's own (`shade [base.shade, cel(...)]`, then the ink), so a terrain or
weathered row keeps its surface under the band. An element of a `shade` list may be
`condition ? program : null`, decided when the document compiles, so a row carries a program only
where it has work for it (`rainWetted` in `worlds/standard/rainfall.puck` composes its pools only
on a row whose look has any). A world that wants every material styled names
the program as its `render.shade` and turns its `render.styled` on; a row with
`styled: continuousStyle` (`enabled: false`) stays unstyled under it. The engine
holds no look of its own.

```text
import "../standard/styles"
palette [celMaterial({ color: "#C9A27E", roughness: 0.6, wrap: 0.35 }, celStyle)]
```

The program bands each light's diffuse cosine, wrapped by the material, and
keeps the light's visibility as a separate factor, `band(cosine) × visibility`,
so the cascades' filtered penumbra keeps its softness and its colour under the
band's edge. `combined: 1` bands the cosine and the visibility together,
`band(cosine × visibility)`, the harder look in which a penumbra snaps to the
band. A short soft terminator joins the two tones; `threshold` places it and
`softness` is its full cosine width. The shade is painted rather than left to
whatever light fills it: `restore` gives each light's shade side that share of
the light back over the half-cosine, and `bleed` is how much of the sky and
bounce's own hue survives (the rest is their luminance), both under the linear
RGB `shadowTint`, with ambient occlusion still affecting them, so a lawn's green
bounce does not turn every shade olive. `form` keeps that share of the cosine's
falloff on the lit side, so a lit mass still reads round. Specular
lobes become bounded discs (`specularSize` is one minus their half-vector
cosine), scaled and softened by coat-adjusted roughness, `softness` and per-pixel
normal turn so matte surfaces, cavities and narrow fillets take no false band.
The banded lights shade the paint flat, metals included; the rim
lights, the environment reflection and ambient occlusion stay in the cel
response as in the continuous one. The program omits the surface phase, so a
banded material keeps its weathering, inset and flow layers as its surface
(an omitted surface phase keeps the layers; a program with one replaces them).
Its result is scene light: the view's display pass applies `render.tone` once,
so a cel pixel passes one tone curve, the same one every other pixel passes.

A palette row can also choose its look live from a state cell, the way a
camera case or a binding layout is chosen: `styleSelect { state:
"state.<row>[.<key>]", cases [ ... ] }` shades the row with the case the cell's
whole value names (an enum member's ordinal, an integer, or a boolean as zero or
one), and with its own `styled` and `shade` while the cell names none. Each case
is a style mark and a program, `{ styled, shade }`; `celLook(style)` writes the
cel pair and `plainLook` the continuous one. Every case's program is declared
by the document, so it is compiled and specialized before a swap; a command
that writes the cell changes only the material's rows and program reference,
so nothing bakes. The debug world's Moth reads her `mothStyle` row this way,
and `moth.style Plain|Cel` swaps her between the two.

`world.styled on|off|toggle` is the live lever over every style. Off shades every
styled material continuously and uninked, a material's own style and the
world's default alike: its program's light and compose phases read as omitted
(`sdfShadeBinding` marks the binding unstyled), so the engine's continuous
response lights it while a surface phase it composes (a terrain or weathered
surface) still runs, and its ink phase reads as omitted too, so one view
compares continuous against cel. On shows every style as authored. With no argument it echoes the choice.
It uses the same render-section grant and session-lever delivery as
`world.ao`, reaches the host, routed worlds and nested views, and contributes
no simulation state. Cel shading needs the programs to run, which is the
default (`world.shade programs`); `world.shade layers` shades every material
by its layers alone.

A material's own style mark is row 22 of its material record, the mode the
pass block's `styleMode` carries for the world's default (`SdfShadeStyle.Mode`), zero
to inherit the default, so a palette edit restyles one material and changes
no mesh.

### Ink

A line is drawn by a program's fourth phase, `ink { }`, which runs once a
pixel after `compose`. It reads the colour under it (`ink.under`), writes a
`color` and a `coverage`, and the engine shows the colour under it moved
toward `color` by `coverage`. The engine holds no line of its own: which
edges are drawn, how wide, what colour and how broken are the program's
arithmetic, and the standard package's are in `worlds/standard/ink.puck`
(`inked`, `hatched`, `standardInk`), which `celMaterial` lays over its band.

What a phase can read of an edge is the stamp's `edge.*` members, which the
view's edge search fills (`passes/sdf-views-filter.hlsli`):

| Member | What it holds |
|---|---|
| `edge.depth` | The display pixels to the nearest occlusion the pixel's surface owns: one form in front of another, or against the sky. The nearer surface owns it |
| `edge.depthGap` | The overhang clearance at that occlusion in render-pixel footprints, so a program tapers shallow steps smoothly |
| `edge.crease` | The display pixels to the nearest fold of the surface, two hits at one depth whose normals turn more than thirty degrees |
| `edge.creaseCosine` | The cosine between the two faces at that fold, so a program draws the folds it wants and tapers the rest |
| `edge.object` | The display pixels to the nearest boundary between two objects at one depth: two placed copies, or two bake groups |
| `edge.material` | The display pixels to the nearest boundary between two materials on one surface |

Each distance reads far (`SdfShadeOps.EdgeFar`) where no edge of its class
lies within the search's reach (`SdfShadeOps.EdgeReach` render pixels). A
pixel measures only to edges on its own surface: the search never crosses an
occlusion or an object boundary, so each side of a boundary draws its own
half of a line from its own program, and a material that wants no line draws
none. A draw clipped by a portal's glass seeds no edge along the cut, and an
object boundary is what the dresser keys apart (`SdfMeshDraw.EdgeKey`,
`SdfMeshRecord.EdgeKeyWord`), distinct across placed copies and separately baked
dynamic groups while uniting the chunks and tiers of one group.

Widths have one unit, the display pixel a viewer sees. `surface.pixel` is the
world size of one at the surface, so a width in metres is that width over
`surface.pixel`, and a line keeps its width at any render scale and through a
portal's fitted window (the pass block's `displayPixels`).

A line that is no jump between pixels comes through the `line` channel: a
light phase may write `line` (the walk keeps the largest over its lights),
the compose phase reads that as `compose.line` and may write its own, and the
ink phase reads the result as `ink.line`. The standard's hatching raises it
where the key light leaves the surface in shade. `ink.exposure` is the view's
exposure, for an ink authored as a display colour.

The ink phase runs only where a line can be: where an `edge.*` distance is
within the reach or `ink.line` is above zero (`sdfShadeInkPhase`). Elsewhere
the pixel keeps its composed colour and no ink instruction executes, so the
costly part of a look runs only on its lines. An ink phase that reads neither
is refused at admission, since it could never run. A view searches for edges
only while a program of its frame reads one (`SdfShadeReads.Edges`, the pass
block's `inkEdges`); a frame with no such program pays nothing.

Ink is part of the lit surface before temporal reprojection and atmosphere,
so existing motion, disocclusion and history clipping apply, and a line
recedes into haze with its surface. Bound displays and portal pictures run no
program, so the view that shows them never inks them, and sky stays in its
existing pass. Glass interfaces search no edge and raise no line yet.

The search adds no dispatch: it runs in the group that filters the view's
shadows, in `sdf.world$views-filter` for a binned view, whose record carries
each pixel's edges to the shading bins as a third word, and in the views
kernel's own group otherwise. The pass-block values participate in the
lighting cadence signature, so live edits request fresh shading and temporal
samples without rebuilding geometry.

### Lighting levers

Several shading terms are exposed as **live levers**—runtime settings a user
flips in `Puck.World` to isolate a term's cost or restyle the frame with no
restart. They ride reserved lanes in a per-frame parameter row, so an unset
frame uploads zero and every default is preserved.

| Verb | Effect | Why you'd use it |
|---|---|---|
| `world.shadows off\|low\|medium\|high` | `off` leaves every light unshadowed and renders or holds no cascade; the other tiers render the cascades at 512, 1024 or 2048 texels a side, a change of tier rebuilding each view's graph once | Isolates the shadow cascades and filter, and trades their memory and fill against sharpness |
| `world.ao on\|off` | `off` forces occlusion to 1; creases brighten | Isolates the occlusion's taps and its filter |

**Curvature shading** adds cavity darkening in creases, rim light on ridges,
and ink lines where curvature spikes, from the record's curvature. The surface
pass estimates it from the interpolated vertex normals in world units
([surface pass](frame-rendering.md#one-render-pipeline)). Authored
`render.lighting.curvature` gains use that same estimate as edge weathering;
flat normals and meshes without vertex normals contribute zero. The rim light
and the ink colour follow the surface's exposed light
([photometric units](#photometric-units-and-exposure)), so they draw no light
lines in a dark room.

---

## Related resources

- How the bake measures gradients and where a view's normal comes from:
  [../reference/gradients-and-normals.md](../reference/gradients-and-normals.md).
- The occlusion, the shadow cascades and the curvature limits:
  [../reference/shading-ao-shadows.md](../reference/shading-ao-shadows.md).
- The field's scale and bound contracts:
  [../reference/lipschitz-and-field-correctness.md](../reference/lipschitz-and-field-correctness.md).
