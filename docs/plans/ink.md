# Ink

Outlines are authored in a `shade` program's `ink` phase over edge distances computed per view (`edge.*`, `worlds/standard/ink.puck`, `worlds/debug/ink-checks.puck`).

## Open build order

1. **Lines in motion (GPU leg):** capture an 8-frame presented pan of `ink-checks.puck` and a busy street with `world.temporal on` at render scales 1.0 and 0.5. Decide whether to build the `slide` resolve output (for contrast retention in motion), segment-joined crossings (if 1 px diagonals scallop), and the minimum standard line width.
2. **The edge search's cost (quiet window):** the search read about 0.9 ms at 2560×1440 against an ink share of 0.4 ms. The key and clip bit now ride the visibility record (`SdfVisibility`). Read `views-filter` and `views` with and without `SDF_VIEWS_OMIT_INK`; if still over, seeds written by the surface pass are the next cut.
3. **Delete style marks and curvature built-ins:** remove `styled`, `styleSelect` (rename to `shadeSelect`), `world.styled` (replace with `world.shade phases`) and `render.lighting.curvature`; move the accents it draws (`SdfCurvature`'s cavity, rim and ink) into `worlds/standard/` with a gallery exhibit; regenerate schema and shaders (`puck schema --check`, `puck shaders generate --check`) so retired spellings refuse by name.
4. **Directional curvature:** emit the two curvature components beside mean curvature from the surface pass and add `curvatureAlong` and `surface.curvatureSpread` to the stamp so rounded forms hold consistent width. *Check:* cylinder device law on both backends, plus `world.detail 0/1/2` captures to decide whether per-vertex interpolated curvature tensors are needed on coarse levels. Today `surface.curvature` is constant per triangle (the gradient of linearly interpolated normals), so curvature-driven paint (barkFace's collar and age, weathering's `edge`) draws triangle patches: take a smooth curvature from the field or per vertex.
5. **Bake part identity and blend margin:** add shape `part`, material-cut part boundaries, per-triangle part id, per-vertex blend margin, visibility-record key word, and `edge.part` / `edge.seam` in the stamp (batch with other bake-kernel edits so meshes rebake once). *Check:* `puck mesh audit --cpu` shows zero part changes across chunk seams and constant-width seam lines on smooth blends.
6. **Ink on glass:** add `surface.contactSlope` and the ink door in the glass stage, keeping ink coverage separate from glass interface alpha in far-then-near composition (`worlds/debug/shade-surface-checks.puck`).

**Later (on demand):** an `edge.direction` attribute; `edges` debug view; cast-shadow edge distance in the light phase; radius-limited jump-flood wide silhouettes; neighbour jump search in the glass target.

---

[Plans](README.md) · [Author shaders](author-shaders.md) · [Frame budget](frame-budget.md)
