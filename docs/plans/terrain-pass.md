# The terrain pass

Generic terrain mechanisms (`SdfReliefMask`, `SdfProgram.ReliefRows`, `SdfMeshShadowCascades.DistantEntry`, `WorldPlacementStamper.SourceTilesOf`) for the valley and alpine/painterly material sets in `worlds/standard/terrain.puck`.

The owner found the valley's walls soft white masses with metre-scale grain, no
material, clipped exposure and no sense of distance, and ruled a real terrain
pass of generic engine capabilities plus two standard terrain material sets,
natural alpine and stylized painterly
([the owner's rulings](valley-and-moons.md#the-owners-rulings)).

## The design

### One relief, three consumers

Terrain relief runs through the creation `noise` facet (`CreationNoiseDocument`),
which `CreationStampEmitter.EmitNoise` lowers to `SdfOp.NoiseDisplace`
(`SdfNoiseDisplacement`) with optional row-form region masks
(`CreationNoiseDocument.Masks`, `SdfReliefMask`, `SdfProgram.ReliefRows`). The
CPU evaluator calls `Pcg3dLatticeNoise.Fbm3` in `Puck.Maths`
(`SdfFieldEvaluator.PointWalk.cs`, `SdfFieldFormulas.ReliefField`), and the HLSL
twin (`sdf-noise.hlsli`) keeps the same PCG3D corner hash so CPU and GPU agree
to the float blend's LSB. Closed-form quintic derivatives live in
`Pcg3dLatticeNoise.ValueNoise3` (`FixedGradient3`), and periodic shading noise
lives in `sdfPeriodicNoise3`.

Today the facet carries fBm value noise up to `SdfProgramBuilder.MaxNoiseOctaves`
(8) octaves with fixed caps (`CreationNoiseDocument.MaxAmplitude`,
`ShapeDocument.MaxSmooth`). The lead's decision is that terrain relief extends
this path (the creation `noise` facet and `SdfOp.NoiseDisplace`) and adds no
separate terrain relief op, because a second op beside it would be a second
implementation of the same lattice relief (AGENTS.md, "One implementation of
everything"). The planned extensions:

- **Kind per band:** fBm, ridged (Musgrave's multifractal: `1 - |n|`, squared,
  weighted by the previous octave) or billow.
- **Domain warp:** a low-frequency vector noise offsets the point first.
- **Erosion mask:** each octave's amplitude is divided by `1 + k·|∇|²` of the
  sum so far, smoothing slopes and keeping detail in gullies and on ridges; the
  quintic interpolant's derivative is closed-form, and the step factor keeps the
  undamped bound, which the erosion divisor can only lower.
- **Region masks:** scale the relief's strength down or off inside authored
  shape regions (`CreationNoiseDocument.Masks`, `SdfReliefMask`), so a basin,
  pad or path stands where its shapes put it.
- **Octaves from kilometres to centimetres**, one series each consumer cuts at
  its own spacing (raising the octave limit to 12, about 2 km down to the bake's
  cell). Octaves whose quarter-wavelength is at least the finest declared
  terrain spacing are geometry: the bake draws them and contact reads them.
  Finer octaves are shading: terrain shading programs read them on the periodic
  lattice (`sdfPeriodicNoise3`, since a centimetre octave 1 km from the origin
  leaves a float about 2^-7 of a cell) to perturb the normal and masks, fading
  where a wavelength falls under two pixel footprints.
- **Relative caps (item 2 of the [open order](#open-order-of-work)):** amplitude at most half the creation's smallest
  shape radius (past that, 3D relief detaches blobs), smooth radius at most half
  the smaller blended shape's least half-extent.

The cut derives from the document alone, so the geometric field is the same on
every machine and nothing feeds back from presentation.

### Contact on the drawn relief

One field serves drawing and contact: a solid placement whose creation carries
relief, or whose shapes meet by a smooth or carving blend, compiles a field
collider whose surface is the creation's fixed-point program (its contact
shapes, their blends and any relief over their union), not its primitives
(`WorldColliderSet.ReliefCollider`). `WorldColliderSet` keeps its grid and
bounds cull, everything else stays analytic, and there is no world-wide switch
to field contact. A body advances by the certified field bound: the solid
field's solvers carry a `CertifiedFieldSweep` over the contact bounds, spending
at most `FixedFieldContactSolver.DefaultSweepBoundsQueryBudget` bound queries
(`WorldSolidField`). Grounding and the slope test read the field's normal, so
the walkable slope is the drawn slope.

Step 7 is what remains: the packet in
[certified field contact](open-items.md#certified-field-contact), and a check
of the sweep's 64-query budget against the Moth's top speed.

### Slope, altitude and curvature materials

Terrain materials are authored shading programs, never a fixed layer table in
the engine ([authored shading](../decisions/rendering.md#authored-shading)).
The standard's `terrain` shade template (`worlds/standard/terrain.puck`)
composes up to four bands, each a material response (colour, roughness,
specular, an amount) under a mask the program computes from the stamp: slope
(the surface normal against up), altitude (a height range, repeating every
`period` metres when one is given, so a band is a stratum), curvature (from
`surface.curvature`) and breakup (two octaves of `lattice` that jitter each
reading). The band count and which readings each band reads are structural,
and every range, width and colour a runtime value, so two sets of one shape are
one program with different data.

Still open: the optional detail relief (a band's normal tilt from the relief's
shading octaves) and the two standard sets. What this needs from the engine is
named as it is found, each as an op or a stamp member with a declared cost: the
shading octaves of the relief above the geometric cut, and a curvature that
describes more than the baked normal field if a look needs gullies finer than
the bake's cell (open generic work with no producer chosen). Regional weather
coatings reach the same programs as lanes and parameters
([weather decision](../decisions/engine-design.md#weather-is-a-regions-composition-of-generic-pieces)).

### Exposure at its cause

An automatic exposure meters the view's own image
([the rendering decision](../decisions/rendering.md#lights-screens-and-the-camera-are-photometric)).
Step 1 reads what is still open from its target: the lighting packet's 18%
grey card under a manual EV, which settles the output transfer; the valley
stops' rock clipping; and the composite's added cost against the composite
alone, a measurement request.

### Distance

**Aerial perspective:** haze extinction becomes per-channel coefficients per
metre (a Rayleigh-weighted blue and a grey Mie term with its forward phase)
over the existing height falloff, authored as a visibility range instead of
`HazeAmount` over `farDistance`. Haze leaves draw distance, and rock fades
toward blue. `SdfAir` and `sdf-atmosphere.hlsli` change together; the valley
plan's spherical shell replaces this flat model later.

### What the bake needs

Each part of a scoped creation already refines its own box
(`WorldShapeDetail.PartsOf` declares a part per shape and one for the relief).
What still holds a sector coarser than its relief declares is one lattice's
fine-sample budget ([what set the cell](#what-set-a-sectors-cell)); the tiles
lift it:

1. **Terrain tiles as residency units.** A static relieved creation larger
   than one tile emits one static instance per cell of a world-axis grid
   (`WorldPlacementStamper.SourceTilesOf`), each the creation's field cut by
   the cell's box grown into its neighbours
   ([the source tile and its seam rule](streaming-and-memory.md#the-source-tile-and-its-seam-rule):
   neighbours overlap and each tile is closed on its own), so each is its own
   group, demanded, baked at the tier its demand chooses, kept and evicted like
   any group. A tile holds only the shapes whose boxes reach it, and its
   closing face takes the palette slot of the first shape that adds solid to
   it. The tile's edge follows the relief's spacing
   (`WorldPlacementStamper.TileReliefCells`); a placement does not yet declare
   it. Only a tile whose own cell can hold surface is emitted, its box the
   hull of the eighth-edge cells that can, grown by the overlap: the copy's
   drawn field's affine enclosure over a box must admit a zero, tested down an
   octree so a box proved wholly solid or wholly air drops every cell under it
   (`WorldPlacementStamper.SurfaceOf`). The same descent certifies the copy's
   solid core, the widest ball about its origin that reaches no cell left open
   (`SdfSolidCore`), which the first tile carries
   (`SdfInstanceRange.Core`): the bake's demand counts no demand point a core
   hides a box from, so ground past a body's horizon bakes nothing finer than
   what no view asks. A closed tile's planned box is its own box, not its
   sphere's cube (`SdfMeshBakeGroup`), so its demand is measured to where it
   is. Still open on the moon: a tile is about 240 m on a 600 m sphere, so
   one near point sets a tier over a fifth of the horizon's arc, and a cold
   bake (about 26 million triangles, near four minutes on a six-core machine,
   the far product's derivation included) is bound by the bake's CPU stages
   (collapse, crossings and contour), the bake's work to make cheaper. A
   sampled profile of that bake puts the CPU at the collapse 18% (a quarter
   of it the error measures, `SdfMeshCollapse`'s `Measure` and
   `MeasureReverse`, which run about 28 times per collapse taken), the
   lattice's surface rows 16% (mostly its fine-sample lookups, `FineValue`
   and `FineSlot`), contour 10%, refinement planning 10% and the CPU mesh
   irradiance 10%, which retraces the probes each landing changes. A
   smaller fixed edge is no answer: at half the edge (about 120 m, about 620
   tiles) a cold bake had landed fewer meshes after three and a half minutes
   with more triangles, because a large tile's fine tier is held by one
   lattice's fine-sample budget (`SdfSampledLattice.MaxFineSamples`) while a
   tile small enough to escape it bakes the 4 mm its nearest point asks over
   all of it. The answer is detail that varies within the ground: tiles at
   several edges, a parent drawn in place of its children where its demand
   allows and never beside them ([virtual geometry](virtual-geometry.md), the
   parent/child alternatives), with no floor baked for a tile no cut selects
   and the far product reading one level. What else remains: the overlap is a share of the tile
   (`WorldPlacementStamper.TileOverlapShare`) rather than the coarsest tier's
   measured error, and the seam is unread in motion. Before building terrain
   tiles at scale, a dedicated terrain research round settles the
   dual-contouring seam rule versus overlap, tile scaling and the cost of a
   height-field hybrid (Lengyel's transition cells join 2:1 grids and were not
   verified for Puck's dual contouring).
2. **The finest tile spacing is the relief's geometric cut**, so contact and
   the nearest drawn mesh agree within the bake's error.

#### What set a sector's cell

The old debug world's north-west valley wall (the `north-west` sector of
`experimental/debug-world/valley.puck`, now prior art) was read with
`puck mesh audit --cpu` while that world was live:

- **Its bound** is a sphere of 1269 m about the ring's centre. It sets nothing:
  the bake's search narrows it in two refinements to the surface's box,
  769 by 613 by 930 m.
- **It asked for** 89 mm, the round section of a moraine ellipsoid, over its
  whole bound, since the one instance declared the finest of its shapes'
  details. Its relief alone asks 1.56 m.
- **It got 3.6 m.** The final lattice of one member has 65 samples along its
  longest axis, so its coarse cell was 14.5 m; the declared detail asked the
  most refinement, eight-fold, everywhere; and the 4 million fine samples one
  lattice may measure (`SdfSampledLattice.MaxFineSamples`) allowed a four-fold
  split. The limit was the detail spread over the bound, through the
  fine-sample budget, not the bound about the origin.
- **With a part a shape** the group bakes on a union's 7.5 m lattice and each
  shape refines its own box. The relief's region covers about 128 thousand
  coarse cells, which the budget splits in three: 2.5 m cells, and 436 thousand
  triangles against 205 thousand.
- **Its declared 1.56 m** needs a five-fold split of those cells, about 26
  million fine samples and a 2.5 GB workspace in one lattice; a 16 million
  budget gives a four-fold split (1.87 m, 773 thousand triangles). Reaching
  the relief's spacing therefore needs the sector split across lattices, which
  the source tiles do. The relief also contours the sector's buried floor-cut
  face, which a relief mask over the slab under the floor would leave flat and
  unrefined.

### The two standard material sets

Both live in `worlds/standard/terrain.puck` as templates that fill a terrain
creation's palette slots in the same order (`terrainRock`, `terrainLedge`,
`terrainScree`, `terrainTurf`, `terrainSnow`) with the terrain program's bands,
so an author switches with one call per sector. Overriding a slot or writing a
third set is ordinary `.puck`.

- **`terrainAlpine()`**, natural: grey-brown rock with a ridged detail normal,
  dark ledges on concave curvature, scree on 30 to 40 degree slopes, turf below
  35 degrees under a treeline altitude, broken snow above an altitude on slopes
  under 45 degrees, rough dielectrics throughout, and a haze preset with a blue
  Rayleigh term.
- **`terrainPainterly()`**, stylized: the same masks with near-zero softness, so
  slopes and altitudes read as flat bands; saturated hues that shift with
  altitude and warm on convex curvature; brush-scale breakup and no centimetre
  detail; a stronger tinted haze. It needs no cel style.
  The valley uses it, with the
  [Canyon workshop pack](../game/art/canyon-workshop-pack/README.md)'s valley
  overview as the reference for its strata, ledges and floor.

Each set ships a matching relief preset (alpine: ridged, warped, eroded;
painterly: billow, broad warp, fewer octaves).

### Risks

- **Bake identity churn.** A field-kernel edit rebakes every mesh; land it in
  the [bake fundamental](open-items.md#bake-proportional-to-change)'s batch of
  kernel edits, so every mesh rebakes once. A relief edit afterwards rebakes
  its own groups, nearest first.
- **Field contact cost.** The certified solve reads the field a few dozen times
  a tick at the rim, each read a few samples per octave, and an identical-box
  cache spares most of its box-bound queries. The next cut is the job system's
  parallel contact work. Contact keeps every geometric octave and its declared
  precision.
- **Loose fields.** Warp and amplitude raise the step factor, slowing the bake
  and the sweep; the erosion mask and relative cap hold it.
- **A program on every wall.** The valley's walls fill the view, so the terrain
  program's static cost is paid on most pixels; its bands are priced in
  `world.budget`.
- **The probes see the base response**, so snow bounces its slot's base colour,
  not the band a program chose
  ([the contract](../decisions/rendering.md#authored-shading)). Each terrain
  slot's base colour is authored as its lighting-representative value.
- **Tile seams.** The seam rule admits a step no taller than two tiers' summed
  error where neighbours differ
  ([the seam rule](streaming-and-memory.md#the-source-tile-and-its-seam-rule)).
  Before building terrain tiles at scale, a terrain research round settles the
  dual-contouring seam rule versus overlap, tile scaling and the cost of a
  height-field hybrid.

### The owner's calls

- The valley wears the painterly set; step 8 demonstrates the ruled direction.
- The debug world's exposure compensation is its authored key, not a stand-in
  for the display encode; haze strength and per-place exposures are authored
  looks in `worlds/standard/` and `worlds/debug/`, not engine defaults.
- The time of day varies and the sun's direction is authored. The valley's
  light runs through an authored cycle, never one fixed sun, so the image
  meter, GI proportional to change and the far cascade are measured across the
  cycle.

## Open order of work

Gap numbers name rows of [the engine gaps](open-items.md#the-engine-gaps).

1. **Image meter checks (GPU leg, [exposure at its cause](#exposure-at-its-cause)):** verify 18% grey card reads 118 ±3 under manual EV, <0.5% clipped rock pixels at valley rim/slope, order-independent EV convergence within 0.05 EV, and composite meter GPU cost.
2. **Relative caps and shape bounds (gap 1, [what the bake needs](#what-the-bake-needs)):** add relative caps on relief and smooth blends and tighten sector bounds so sectors bake at declared spacing without raising warm-boot bake work; finish terrain source tiles ([streaming](streaming-and-memory.md#open-build-order) step 10).
3. **Relief mask remainder (gap 4):** the mask is built in the row form of [the relief mask design](terrain-pass/relief-mask-design.md#the-row-form); what remains is its steps [B](terrain-pass/relief-mask-design.md#b-the-band-as-a-wavelength) and [C](terrain-pass/relief-mask-design.md#c-kernel-agreement-kernel-cost-and-the-look), the `mask` construct and its spelling pair, and the RELIEF MASK exhibit's headless test and the lake's capture on Direct3D 12:
   - *Band as wavelength:* make `CreationNoiseDocument.DetailSpacing` and `WorldColliderSet.ReliefField` read the narrowest mask fade band so thin masked strips refine accurately (`puck mesh audit --cpu`).
   - *GPU agreement and cost:* compare kernel vs CPU bakes of masked sectors and measure bake-kernel bytecode/GPU cost to decide whether mask rows stay before the relief instruction or jump past it.
   - *Shading octaves:* pack typed masks for the shading stage so terrain programs can read mask weights.
4. **Terrain programs reading (gap 2):** measure frame-bar cost with a `terrainMaterial` program on every wall and add band detail relief.
5. **Far shadows GPU leg (gap 3):** verify ridge shadows on far walls under a moving sun at the frame bar (`world.residency` shadow timing).
6. **Aerial perspective (gap 13):** decouple haze extinction from `farDistance` (`SdfSky.PackAtmosphere`) so changing draw distance never alters nearer rock shading.
7. **Certified field contact ([contact on the drawn relief](#contact-on-the-drawn-relief)):** close remaining steep-face (58°), rim creep and close-to-slope clearance defects in [certified field contact](open-items.md#certified-field-contact).
8. **Standard material sets and valley rebuild:** complete `terrainAlpine()` and `terrainPainterly()` presets in `worlds/standard/` (both compiling clean under `--strict`) and apply the painterly set when the valley is rebuilt outside `experimental/debug-world/`.

---

[Plans](README.md) · [Valley and moons](valley-and-moons.md) · [Streaming and memory](streaming-and-memory.md)
