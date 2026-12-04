# Author shaders

The `shade` language, canonical lowering, interpreter, per-program specialization (`SdfShadeKernels`), tile binning, work planner and world-level `shades` content table are built ([decision](../decisions/rendering.md#authored-shading)).

## Open steps

1. **Bar-device decision matrix (GPU leg):** measure tier-1 unsplit, tier-1 binned, tier-2 unsplit and tier-2 binned columns against base across the matrix rows (no programs, full-screen cap-cost adversarial program, standard set, mixed cold tiers, nested views) on the RTX 2060 and Steam Deck, plus Direct3D 12 per-bin occupancy. Pick the cheapest passing column per device; add per-program tile partitioning only if a device's program bin misses its bar.
2. **Calibrate work bound and enable device-loss quarantine:**
   - Calibrate `SdfShadeProgram.MaxWork` from the slowest bar device's throughput on the interpreted full-screen cap-cost row.
   - Turn `SdfWorldResidency.InFlightShadeIdentities` device-loss marks into a sticky quarantine that substitutes the standard neutral default program until the document changes the program's canonical stream, reported in `world.budget` and `world.shaders.status`. *Check:* `gpu.faults` mid-frame quarantines in-flight identities on both unsplit and binned paths; editing and reloading clears only the edited program.
3. **Delete fixed-function shading layers (after colour-conversion checks):** remove `world.shade programs|layers`, `SdfWeathering`, `SdfInset`, `SdfRadialPaint`, `SdfFlow`, `PaletteWeatheringDocument`, `PaletteInsetDocument`, `PaletteFlowDocument`, `SdfMaterialLayers.IsValid`, their `SdfAppearance.Pack` rows and `shade-layers.hlsli`/`shade-weathering.hlsli`/`shade-flow.hlsli`. Keep base response, glass, paint shape descriptors, lanes, flow clock and the view edge search. Regenerate schemas (`puck schema`) so retired fields refuse by name.
4. **Post-migration follow-ups (as needed):**
   - Evaluate surface phases for irradiance probe hits so painted/snow-covered surfaces bounce their shaded colour.
   - Add an authored `sample` op over image data with declared tap/filter/LOD cost bounds in `world.budget`.
   - Add the deferred screen-effect post-process hook.
5. **Measured shading/bandwidth experiments:** benchmark planar per-pixel visibility storage against strided records (`views` vs `resolve`/`filter`/`composite`); test decoupled per-view probe lookup for compatible receivers; test a fixed-grid exposure meter sharing sampling with screen-glow reduction.

---

[Plans](README.md) · [Ink](ink.md) · [Rendering](rendering.md) · [Decisions](../decisions/rendering.md#authored-shading)
