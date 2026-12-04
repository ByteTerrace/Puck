# The water feature

Builds the water feature lab (`worlds/debug/labs/`, standard imports only, carrying forward the hydrology arc from prior-art `experimental/debug-world/water*.puck`: glacial melt, waterfall, river, pool, reservoir/aquifer, evaporation and weather). Built: glass medium scatter/contact and two-interface glass shading (`SdfGlass`, `sdfGlassLitAt`, W1), advected flow layers (`SdfFlow`, `sdfApplyFlow`, W2), and hydrology lattices in `worlds/standard/`.

## Open engine gaps (before look sculpting)

- **Gap 5 — Depth-over-bed water response:** `sdfGlassThicknessAt` uses view-ray path length alone with one scatter colour and coefficient, flattening shallow banks and hiding submerged stones. First compare the same sloping bed overhead vs grazing angle to separate path-length haze from material response, then expose bed depth if needed.
- **Gap 15 — Presentation particle pool (W3):** build a generic GPU presentation particle pool for waterfall spray, plunge splashes and foam rings/streaks.
- **Gap 8 — Moving cutter with relief:** allow a retreating glacier cut on a relieved creation without shrinking the whole creation ([bake detail](open-items.md#bake-detail)).
- **Gaps 1 and 4 — Terrain spacing and relief masks:** close remaining relief-mask wavelength/GPU steps in [the terrain pass](terrain-pass.md#open-order-of-work).

## Open lab and measurement work

1. **Visual elements first:** concept pack (`docs/game/art/`) and standard-package materials for snow, rain, water and ice at the visual bar by day and night.
2. **Hydrology loop in the lab:** rebuild the glacier/lake, falls ribbon with wet-rock lane, stone-lined pool and readable glass reservoir chamber in `worlds/debug/labs/`, then connect melt -> fall -> evaporation -> weather.
3. **Quiet-window GPU check:** measure glass pass GPU timing and register count against `views` (`world.gpu-timing`).
4. **Deferred:** live-arena stage checkpoint verb (D1) if a second long-arc feature needs snapshot jumps; optional field-driven flow velocity (W2b) and bounded screen-space glass reflections (W4b) gated by captures.

---

[Plans](README.md) · [Terrain pass](terrain-pass.md) · [Open items](open-items.md#water)
