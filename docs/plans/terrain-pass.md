# The terrain pass

Generic terrain mechanisms for the valley and alpine/painterly material sets in `worlds/standard/`. Built: scoped per-part refinement, row-form relief masks (`SdfReliefMask`, `SdfProgram.ReliefRows`; `ReliefWeight` deleted), terrain shading programs (`valleyRockBands`), distant shadow map (`SdfMeshShadowCascades.DistantEntry`), and source-tile core (`WorldPlacementStamper.SourceTilesOf`).

## Open order of work

1. **Image meter checks (GPU leg):** verify 18% grey card reads 118 ±3 under manual EV, <0.5% clipped rock pixels at valley rim/slope, order-independent EV convergence within 0.05 EV, and composite meter GPU cost.
2. **Relative caps and shape bounds (gap 1):** add relative caps on relief and smooth blends and tighten sector bounds so sectors bake at declared spacing without raising warm-boot bake work; finish terrain source tiles ([streaming](streaming-and-memory.md#open-build-order) step 10).
3. **Relief mask remainder (gap 4):**
   - *Band as wavelength:* make `CreationNoiseDocument.DetailSpacing` and `WorldColliderSet.ReliefField` read the narrowest mask fade band so thin masked strips refine accurately (`puck mesh audit --cpu`).
   - *GPU agreement and cost:* compare kernel vs CPU bakes of masked sectors and measure bake-kernel bytecode/GPU cost to decide whether mask rows stay before the relief instruction or jump past it.
   - *Shading octaves:* pack typed masks for the shading stage so terrain programs can read mask weights.
4. **Terrain programs reading (gap 2):** measure frame-bar cost with `valleyRockBands` on every wall and add band detail relief.
5. **Far shadows GPU leg (gap 3):** verify ridge shadows on far walls under a moving sun at the frame bar (`world.residency` shadow timing).
6. **Aerial perspective (gap 13):** decouple haze extinction from `farDistance` (`SdfSky.PackAtmosphere`) so changing draw distance never alters nearer rock shading.
7. **Certified field contact:** close remaining steep-face (58°), rim creep and close-to-slope clearance defects in [certified field contact](open-items.md#certified-field-contact).
8. **Standard material sets and valley rebuild:** complete `terrainAlpine()` and `terrainPainterly()` presets in `worlds/standard/` (both compiling clean under `--strict`) and apply the painterly set when the valley is rebuilt outside `experimental/debug-world/`.

---

[Plans](README.md) · [Valley and moons](valley-and-moons.md) · [Streaming and memory](streaming-and-memory.md)
