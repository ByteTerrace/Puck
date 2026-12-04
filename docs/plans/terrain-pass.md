# The terrain pass

Generic terrain mechanisms for the valley and alpine/painterly material sets in `worlds/standard/`. Built: scoped per-part refinement, row-form relief masks (`SdfReliefMask`, `SdfProgram.ReliefRows`; `ReliefWeight` deleted), terrain shading programs (`terrainBand` and `terrainMaterial` in `worlds/standard/terrain.puck`), distant shadow map (`SdfMeshShadowCascades.DistantEntry`), and source-tile core (`WorldPlacementStamper.SourceTilesOf`).

The owner found the valley's walls soft white masses with metre-scale grain, no
material, clipped exposure and no sense of distance, and ruled a real terrain
pass of generic engine capabilities plus two standard terrain material sets,
natural alpine and stylized painterly
([the owner's rulings](valley-and-moons.md#the-owners-rulings)).

## The design

### One relief, three consumers

Terrain relief is one generic field op, `TerrainRelief`, whose parameters are
authored data on the creation:

- **Kind per band:** fBm, ridged (Musgrave's multifractal: `1 - |n|`, squared,
  weighted by the previous octave) or billow.
- **Domain warp:** a low-frequency vector noise offsets the point first.
- **Erosion mask:** each octave's amplitude is divided by `1 + k·|∇|²` of the
  sum so far, smoothing slopes and keeping detail in gullies and on ridges; the
  quintic interpolant's derivative is closed-form.
- **Region masks:** the relief's strength is scaled down, or switched off,
  inside regions the author draws with shapes, so a basin, a pad or a path
  stands where its shapes put it.
- **Octaves from kilometres to centimetres**, one series each consumer cuts at
  its own spacing. Octaves whose quarter-wavelength is at least the finest
  declared terrain spacing are geometry: the bake draws them and contact reads
  them. Finer octaves are shading: the terrain's shading programs read them to
  perturb the normal and their masks, fading where a wavelength falls under two
  pixel footprints.

The cut derives from the document alone, so the geometric field is the same on
every machine and nothing feeds back from presentation.

The evaluator calls `Pcg3dLatticeNoise.Fbm3` in `Puck.Maths`
(`SdfFieldEvaluator.PointWalk.cs`); that shared implementation carries the
closed-form derivative, band kinds and warp. The HLSL twin keeps the PCG3D
corner hash, so CPU and GPU agree to the float blend's LSB. The step factor
keeps the undamped bound, which the erosion divisor can only lower. Caps are
relative: amplitude at most half the creation's smallest shape radius (past
that, 3D relief detaches blobs), smooth radius at most half the smaller
blended shape's least half-extent. The octave limit is 12, about 2 km down to
the bake's cell. Shading octaves hash on the periodic lattice
(`sdfPeriodicNoise3`): a centimetre octave 1 km from the origin leaves a float
about 2^-7 of a cell.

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

### Distance

**Aerial perspective:** haze extinction becomes per-channel coefficients per
metre (a Rayleigh-weighted blue and a grey Mie term with its forward phase)
over the existing height falloff, authored as a visibility range instead of
`HazeAmount` over `farDistance`. Haze leaves draw distance, and rock fades
toward blue. `SdfAir` and `sdf-atmosphere.hlsli` change together; the valley
plan's spherical shell replaces this flat model later.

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

1. **Image meter checks (GPU leg):** verify 18% grey card reads 118 ±3 under manual EV, <0.5% clipped rock pixels at valley rim/slope, order-independent EV convergence within 0.05 EV, and composite meter GPU cost.
2. **Relative caps and shape bounds (gap 1):** add relative caps on relief and smooth blends and tighten sector bounds so sectors bake at declared spacing without raising warm-boot bake work; finish terrain source tiles ([streaming](streaming-and-memory.md#open-build-order) step 10).
3. **Relief mask remainder (gap 4):** the mask is built in the row form of [the relief mask design](terrain-pass/relief-mask-design.md#the-row-form); what remains is its steps [B](terrain-pass/relief-mask-design.md#b-the-band-as-a-wavelength) and [C](terrain-pass/relief-mask-design.md#c-kernel-agreement-kernel-cost-and-the-look), the `mask` construct and its spelling pair, and the RELIEF MASK exhibit's headless test and the lake's capture on Direct3D 12:
   - *Band as wavelength:* make `CreationNoiseDocument.DetailSpacing` and `WorldColliderSet.ReliefField` read the narrowest mask fade band so thin masked strips refine accurately (`puck mesh audit --cpu`).
   - *GPU agreement and cost:* compare kernel vs CPU bakes of masked sectors and measure bake-kernel bytecode/GPU cost to decide whether mask rows stay before the relief instruction or jump past it.
   - *Shading octaves:* pack typed masks for the shading stage so terrain programs can read mask weights.
4. **Terrain programs reading (gap 2):** measure frame-bar cost with a `terrainMaterial` program on every wall and add band detail relief.
5. **Far shadows GPU leg (gap 3):** verify ridge shadows on far walls under a moving sun at the frame bar (`world.residency` shadow timing).
6. **Aerial perspective (gap 13):** decouple haze extinction from `farDistance` (`SdfSky.PackAtmosphere`) so changing draw distance never alters nearer rock shading.
7. **Certified field contact:** close remaining steep-face (58°), rim creep and close-to-slope clearance defects in [certified field contact](open-items.md#certified-field-contact).
8. **Standard material sets and valley rebuild:** complete `terrainAlpine()` and `terrainPainterly()` presets in `worlds/standard/` (both compiling clean under `--strict`) and apply the painterly set when the valley is rebuilt outside `experimental/debug-world/`.

---

[Plans](README.md) · [Valley and moons](valley-and-moons.md) · [Streaming and memory](streaming-and-memory.md)
