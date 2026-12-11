# Illumination

Direct light, role-indexed shadow cascades (`SdfLights.RoleSlot`, `SdfMeshShadowCascades`) and GPU probe tracing (`SdfMeshProbeGpuWork` on `SdfGpuWork`): decisions live in [rendering decisions](../decisions/rendering.md#global-illumination).

## Open build steps

1. **A display's light in the volume:** a display (a `screens[]` row, or a session screen with any projection but `window`) lights views only as direct `ScreenEmission`. The volume samples a face's picture as an emitting patch only when the face is an opening (`SdfWorldTables.PackOpeningLights` reads the slots `SdfScreenFace.Opening` marks, which `WorldPrototypeFacets.IsOpening` chooses for a portal window), so a display's light never bounces. Bring every display's emission into the relight through the same emitter path as a window, labelled with its reduction so a cut withdraws it (`SdfMeshIrradiance.Withdraw`). *Check:* in the session-cut lab, a display's emission lights the room it faces through the volume, with no portal counterpart (`world.probe` near the screen reads its colour). After a cut, `[sdf.mesh-gi]` shows `withdrawals=` incremented and `floor=` raised, and those probes read unlit.
2. **Direct light remainder:** on the receiver-conditioned caster culling across cascades (`sdf-mesh-occlusion.comp.hlsl`), fold the eye-centred cascade set and terrain far shadow map (`SdfMeshShadowCascades.DistantEntry`) into one primary-role set; clear glass shadows by tile; scale shadow/AO biases and `NormalBias` with body/scene scale. Verify sun/moon role exchange and far-shadow captures on both backends.
3. **Lighting proportional to change:**
   - Replace the last CPU sky renderer, the candidate projection `SdfSkyEnvironmentRefresh.Owes` renders on the frame thread to decide whether a procedural sky's change crosses a display code, with a decision the GPU sky pass makes; the probe lighting already reads that pass's map (`SdfWorldTables.SkyReading`).
   - Store indirect light per source group and combine at publication (after pricing memory against `SdfProgramBuilder.MaxScreenSurfaces`) so colour/intensity changes to one light or screen need zero retraces.
   - Rescale unreached probes by mean sun/sky change while non-multiply edits relight the grid, and stop lockstep moving-sun ticks from relighting the whole window every tick.
4. **Bitmask ambient occlusion and bent normal:** replace the screen-space obscurance taps (`sdfMeshAmbient`, whose tap count the quality table sets) with a visibility-bitmask march over the depth pyramid and carry the bent normal into the visibility record and probe gather. *Check:* foliage free of dark halos in `world.debug-view ao` with `surface` GPU time held.
5. **Lights and screens:** add LTC area lighting for screens, portal openings and rectangles; bring screens into the unified light selection (range from luminance/area, probe visibility, wake bright out-of-view screens); add budgeted local spot/point shadow residency with named overload deferral. Also evaluate a per-screen-cell shadow ray (through the existing any-hit probe trace) for traced ranged lights to fix coarse probe-spaced floor shadow patches.
6. **Openings, area emitters and shared probe pool:** represent static emitting faces as area emitters sharing step 3's store; carry disclosure-gated pre-exposure light across portal openings ([disclosure](disclosure.md)); unify probe pools across residencies under one `Lighting` budget with an authored probe-level table in `worlds/standard/` (today only the middle level's spacing and look-ahead are authored, `render.indirect.window` as `SdfIndirectWindow`; the rest of the table is engine data, `SdfMeshIrradiance.LevelsOf`).
   - Emissive faces light the world only where a probe's fixed rays meet them, so the gallery's narrow ceiling strips leave rows of blotches. Integrate an emitter over its solid angle: static emissive faces as area sources in the relight's local part and, near field, in the views pass. `lightsAs: Face` (`SdfProgramBuilder.EmitterFace`) can already light a near field. This is a design lane with review, and it owns the interior blotches and the stair stains `world.probe` names an emitter for.
   - Emitter faces cover a static box's front face only. Owed: a tube form for a sweep's core (the flaw's neon, `worlds/gallery/building/flaw.puck`), a face on a stamp riding a slot (`PoolShapeFrame.EmitterFace`), a glyph-decal screen's light, the trace's reading of paints at the hit, and a lane-driven emissive's reduction re-running as lanes move. An emitter face does not enter the relight (`SdfMeshIrradiance.Lighting.Capture`), so its light bounces nowhere; a bound screen's is step 1.

## Cel shading

Cel is the debug world's treatment (the owner's ruling,
[recorded in the decision](../decisions/rendering.md#a-light-is-shadowed-wherever-it-lights-and-cel-shading-is-a-style-per-material)):
every place opts in through its materials and is judged under it. The built
mechanism carries it: a style per material with the world's default,
`band(cosine) × visibility` with the penumbra kept, and rim light, reflections
and ambient occlusion surviving the band
([the handbook](../rendering/sdf/handbook/lighting-and-shading.md#cel-shading)).
The cel-specific work left:

- **The band under indirect light.** Indoors a banded material is lit mostly by
  the traced bounce, which a style tints as its shadow band, so it reads as its
  shadow tone. The band's colour should come from the probes' bounce and the sky
  tint along the bent normal, multiplied by the style's tint, through the
  authored `bleed`, `receive` and indirect-tint path, not a second lighting
  model. Whether the hall's band warms under its white lamps is the style's
  authoring.
- **Outlines against the meadow and the portals.** The depth and normal edge
  test runs before the temporal resolve, so thousands of animated blades are the
  stress case for ink shimmer, and portal pictures for ink bleeding onto a
  picture the style must leave alone.
- **A dawn leg.** With the sun near the horizon the standard style's threshold
  puts every horizontal surface in the shadow band, so a penumbra check under a
  cel style needs a style whose threshold sits below the low sun's cosine.

## After the GPU trace

- **A lighting jump shown whole:** views read only the generations the volume accepted ([the publication door](../decisions/rendering.md#the-probe-volumes-work-list-publication-door-and-readiness)), one a batch, so a jump whose relight spans several batches shows the window partly relit until its last batch lands, and its bounce arrives over the next relights (`SdfMeshIrradiance.JumpRelights`). A second table flipped at each publication was weighed there and set aside for its memory. Whether a jump should be shown whole, and by what, is open.
- **Shared hit lighting and visibility bits:** deduplicate cached probe hits into surface entries (keyed by quantized position cell, normal, material, level, instance) after step 2, shade each entry once, and store geometry-only surface-to-light visibility bits invalidated by changed bounding boxes. Measure folding ratio (>=4:1) and cube error against the CPU oracle before adopting.
- **Stable trace mesh and coarse-to-fine convergence:** keep a finer trace mesh for groups whose floor `SdfMeshTraceJudge` declines, judge floors directly against the authored field rather than a finer tier, and evaluate coarse-to-fine level convergence and optional disk caching of camera-independent probe hits.
- **Field-assisted visibility comparison:** once the trace mesh is stable, compare triangle hierarchy alone vs CPU certified empty boxes (`SdfFieldEvaluator.TryCertifiedLineOfSight`) vs GPU sparse visibility bricks on rays/sec at equal quality; keep a field path only if it beats triangles with zero false-clear leaks.
- **Per-vertex probe visibility weights (conditional):** if the 16-probe gather stays costly, evaluate precomputing static per-vertex probe visibility weights from `SdfFieldEvaluator.TryCertifiedLineOfSight`, keeping full gather for moving bodies.
- **Moving-sun and turn-retrace readings:** measure `SdfMeshIrradiance.WindowAnchor` turn retraces and split moving-sun drains into kernel time, fence round trips and host work.

---

[Plans](README.md) · [Rendering](rendering.md) · [Open items](open-items.md#lighting-and-gi)
