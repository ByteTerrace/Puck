# Text and glyphs

Rendering crisp text in a 3D signed distance engine faces a classic mathematical trade-off. Single-channel signed distance textures obey the 1-Lipschitz bound required for safe 3D geometry, yet bilinear filtering rounds off sharp font corners. Multi-channel signed distance fields (MSDF) solve corner rounding by taking `median(r, g, b)` across three edge-colored channels—but channel crossover kinks in that RGB median can violate the 1-Lipschitz guarantee and cause 3D sphere tracing to overshoot thin strokes.

Puck resolves this trade-off with **MTSDF** (multi-channel RGB plus true single-channel alpha) font atlases and splits text into **three purpose-built tiers**:

```mermaid
flowchart TD
    A["MTSDF font atlas (RGBA)"]
    Alpha["Alpha channel (true 1-Lipschitz SDF)"]
    Rgb["RGB channels (MSDF sharp-corner median)"]
    G["Glyph geometry (3D extruded or engraved)"]
    D["GlyphDecal (emissive ScreenSlab text)"]
    S["Surface text paint (lit pigment and math)"]

    A --> Alpha
    A --> Rgb
    Alpha --> G
    Rgb --> D
    Rgb --> S
```

1. **Marchable `Glyph` geometry** — samples the true single-channel **alpha** field to build extruded, engraved, or embossed 3D solids that cast shadows and participate in blends.
2. **Screen `GlyphDecal`** — samples the **RGB median** at shade time to render crisp, dense reading text on a display's `ScreenSlab`.
3. **Surface text paints** — samples the **RGB median** at shade time on any lit material surface, supporting live world-state templates, animated markup, and typeset math equations without touching the distance field or mesh bake.

## The glyph atlas

`SdfGlyphAtlas` carries the single tightly packed RGBA image (`Width * Height * 4` bytes, row-major, top-down) bound by the SDF engine. On the CPU, `Puck.Text.PackedFontAtlasCatalog` tracks every logical font's metrics and glyph rectangles remapped into that shared atlas image.

Because a `Glyph` instruction encodes only packed UV coordinates rather than raw pixel data, atlas identity is tracked strictly:

- Every `SdfProgram` records the content hash of the atlas its glyphs reference (`SdfProgram.GlyphAtlas`, sourced from `FontAtlasImageData.ContentHash`).
- Every mesh-bake group containing a glyph folds that hash into its geometry cache key, so replacing atlas pixels under the same UVs automatically rebakes affected geometry.
- Because one atlas binds per program, `SdfProgramBuilder.Glyph` refuses to mix glyphs from two distinct atlas images in one builder. Pack multiple logical fonts into one `PackedFontAtlasCatalog` instead.

### Atlas generation and upload

`ManagedFontAtlasGenerator` is Puck's deterministic in-process generator for author-provided OpenType fonts and collections (`.ttf`, `.otf`, `.ttc`, `.otc`):

- Parses Unicode `cmap` tables, font metrics, simple and composite TrueType quadratic outlines, and CFF/CFF2 Type 2 cubic charstrings (CFF2 variable outlines evaluate at default design coordinates; zero-based TTC/OTC face selection is supported).
- Resolves overlapping contours into clean filled boundaries before edge coloring, shelf-packs glyph rectangles, and computes MTSDF channels (RGB multi-channel distance for crisp shade-time corners, alpha true single-channel distance for geometric evaluation). See [Generation options and glyph selection](../../reference/text.md#generation-options-and-glyph-selection) for approximation and refusal ceilings.
- Flattens pair kerning from GPOS `kern` PairPos formats 1 and 2 (including extension lookups), falling back to the legacy horizontal `kern` table when GPOS supplies none; contextual positioning is not read.
- Pre-baked MTSDF atlases remain supported for fixed engine UI, while raw coverage-only images are suitable only for shade-time text—never for marchable geometry.

`SdfWorldTables.SetGlyphAtlas` uploads atlas pixels only when the immutable catalog reference changes, so reloading a world swaps or removes fonts without rebuilding the SDF engine and unchanged frames pay zero upload cost.

## Marchable geometry

`SdfProgramBuilder.Text` lays out a string through `Puck.Text.TextLayout` (honoring `TextLayoutOptions` for greedy line wrap, block alignment, tracking, and line-height scale) and emits one self-contained `ResetPoint` + transform + `Glyph` segment per drawn character. Supplying an optional `dynamicSlot` prefixes each glyph chain with `TransformDynamic` so an entire 3D text run tracks a moving or animated placement pose.

Each `Glyph` instruction packs its cell and sampling parameters into eight lanes:

| Lanes | Packed fields |
|---|---|
| `Data0.x`, `Data0.y` | `unorm2x16`-packed bottom-left and top-right atlas UVs (reinterpreted integer bits). |
| `Data0.z` | `distanceScale` (atlas distance range in texels multiplied by world units per texel). |
| `Data0.w` | `extrudeHalfDepth` along the text plane normal. |
| `Data1.x` | ISA-wide smooth blend radius. |
| `Data1.y`, `Data1.z` | Cell `halfWidth` and `halfHeight` in world units. |
| `Data1.w` | Host-computed **sampling correction** in $(0, 1]$. |

### Slope safety and far-field culling

Eight-bit texel quantization, bilinear filtering, `unorm16` UV packing, and non-square cells can each push a sampled texture field's gradient slightly above $1$. To keep marchable glyphs conservatively 1-Lipschitz, `SdfProgramBuilder.Glyph` computes a reciprocal derivative bound from the immutable decoded atlas pixels (`AlphaGradientBound`) and stores it in `Data1.w` (metadata-only atlases fall back to the worst-case RGBA8 slope).

In `sdfGlyph` (`field/sdf-shapes.hlsli`), evaluation runs in two stages:

1. **Far-field band cull** — Outside the encoded distance band (`dQuad >= 0.5 * distanceScale`), the atlas texels are saturated and carry no additional information beyond the cell boundary. The shader skips the texture fetch completely and returns the exact extruded quad distance—giving both fast culling and a conservative far field. Kernels without a bound atlas fall back to that exact same `sdfGlyphQuad` box.
2. **In-band alpha sampling** — Inside the band, `sdfGlyphSampleField` performs a manual 4-tap bilinear reconstruction on the **alpha** channel (avoiding ±1 LSB hardware-sampler variance across DXIL and SPIR-V), converts the value to world units, applies the `Data1.w` slope correction, takes `max` with `dQuad`, and extrudes along Z.

> [!WARNING]
> Never march or extrude the RGB median channel. Although `median(r, g, b)` is continuous enough for shade-time coverage, channel crossover kinks can violate the 1-Lipschitz distance bound. Always sample alpha for `Glyph` geometry, and always upload the exact atlas pixels and dimensions used when building the instructions.

The fixed-grid overlay pack is a separate consumer that accepts only equal-sized, integer-aligned cells and refuses variable-cell proportional atlases.

### The lettering stroke rule

Thin letter stems expose a classic volumetric meshing hazard: when a mesh tier's dual-contouring cell is wider than a letter's stroke width or relief depth, lattice edges hop completely across the stroke and shatter readable words into floating fragments.

Puck prevents broken lettering with a deterministic, tier-aware stroke rule shared by `sdfGlyph` and `SdfFieldEvaluator`:

| Parameter | Constant | Value / Meaning |
|---|---|---|
| **Assumed thinnest stroke** | `SdfProgramBuilder.GlyphStrokeEms` | `0.08f` em (covers thin horizontal bars of regular sans faces). |
| **Requested bake detail** | `SdfProgramBuilder.GlyphDetail` | $\min\!\left(\lvert \text{extrudeHalfDepth} \rvert,\; \dfrac{0.08}{3}\cdot\text{worldEmHeight}\right)$ — requests `GlyphStrokeCells = 3` cells across the thinnest stroke so ribbons retain continuous interior samples. |
| **Program stroke scale** | `SdfProgram.GlyphStroke` | Minimum `(GlyphStrokeEms * atlas.Size) / atlas.DistanceRange` across all fonts in the program (in units of `distanceScale`). |
| **Coarse-tier thickening** | `SdfProgramBuilder.GlyphThickenCells` | `2.5f` cells — when a group's tier cell (`SdfMeshTier.Cell`) is coarser than requested, `sdfGlyph` widens strokes toward `2.5` cells and raises `halfDepth` to at least `1` cell. |
| **Band cap** | `SdfProgramBuilder.GlyphWidenShare` | `0.9f` — widening never exceeds 90% of the half distance band (`0.5 * distanceScale`), staying strictly inside the unsaturated atlas range. |
| **Dropout floor** | `SdfProgramBuilder.GlyphHoldCells` | `2.0f` cells — if the widened stroke still spans fewer than 2 cells, `sdfGlyph` returns `max(sdfExtrude2D(dQuad, p.z, halfDepth), cell)`. |

When a coarse tier falls below the 2-cell hold floor, the glyph field stands at least one cell clear of its box, so that tier meshes the underlying carrier face cleanly blank rather than as broken speckles or solid blocks. As the camera moves closer and a finer tier activates, its strokes fit cleanly and replace the blank coarse mesh via `SdfMeshPathBake`'s tier-replacement rule. At or finer than the run's requested detail, zero thickening occurs.

Every lattice in a bake group receives the same `(GlyphCell, GlyphStroke)` tuple through `SdfMeshBakeRequest.Glyphs` so coarse taps, fine taps, gradients, and material reads all see one consistent field, while `SdfMeshBakeGroup.GlyphCell` inflates the group's bounding box by one cell to enclose raised relief.

## Glyph decals

Emitting a full 3D `Glyph` instruction segment for every letter on a dense terminal, status screen, or menu would waste both instruction budget and baked triangles. `GlyphDecal` renders crisp, multi-line text onto a `ScreenSlab` purely during shading (`sdfSampleGlyphDecal` in `shade/sdf-environment.hlsli`). Decals never enter the distance field, so they pay zero mesh-bake cost and do not cast geometric silhouettes or carve solids.

World documents author decals as a screen source (`{"$type": "text", ...}` on a `screens[]` entry or a placement's creation-face override). The frame source packs each line into per-cell words against the font catalog and uploads only when content changes (`SdfWorldTables.SetScreenDecal`).

A view through a window uses the destination screen’s authored luminance and exposure adaptation even when no seat occupies the destination. The binder reads that policy from the disclosed window level. A text screen has no source image or mapping, so its grid and display settings can be checked separately. The `luminance` in `world.residency` is in nits. An omitted luminance defaults to 1 nit.

The presenter and each routed scene reconcile decal providers against the delivered screen span. This includes gaps in authored identities and the reserved band for creation faces. A scene attached before disclosure starts with no screens. The first delivery installs the providers even if the scene stays attached. A removed identity releases its slot on the next bind. In `world.residency`, `glyph-atlas` identifies the bound atlas and `text-grids` counts the latest nonempty screen grids. `text-slots` describes surface text paints. Each `text-screen` line reports the actual packed grid, the nonblank glyph count, the carrier half extents and luminance. Its `map-word` should equal `slot` plus one. A missing slot means the screen is outside the current resident set.

> [!IMPORTANT]
> Keep the carrier `ScreenSlab` and decal frame aligned, and never try to fake a flat decal by placing coplanar boolean `Glyph` geometry flush against a slab. When two shapes share an exact zero-distance plane, floating-point rounding flips which surface wins by a fraction of an ULP from pixel to pixel, causing severe speckling across the face.

## Surface text

Where a `GlyphDecal` glows as an emissive screen picture, a **surface text paint** draws lettering directly into a lit material's albedo at shade time. Inside each glyph, the surface takes the paint's ink color and receives full scene shadows, direct lighting, reflections, and weathering just like painted pigment. Surface text never enters the distance field or triggers a mesh bake, and any paint attached to a shape rides that shape's dynamic motion automatically.

World documents author surface text through a palette paint's `text` facet (`PalettePaintTextDocument`).

### Slot architecture and spatial grid packing

```mermaid
flowchart TD
    T["PalettePaintTextDocument template"]
    W["WorldSurfaceTexts (dirty mirror slots)"]
    L["TextLayout or MathLayout"]
    G["SdfSurfaceTextLayout.IndexedEntries (grid)"]
    B["sdfDecalCells buffer (after screens)"]
    S["sdfSurfaceTextInk (cell lookup and coverage)"]

    T --> W
    W --> L
    L --> G
    G --> B
    B --> S
```

- **Slot identity and versioning** — Each distinct text paint receives a slot index in `SdfPaint.Text` (`0 .. SdfSurfaceTextLayout.MaxTexts - 1`, max `4096` slots per world), assigned in document order by `WorldPresentationManifest.SurfaceTexts`. `ISdfSurfaceTexts` versions each slot independently so `SdfWorldTables.SyncSurfaceTexts` uploads only changed slots. Because slot runs sit right after screen descriptors in `sdfDecalCells`, updating live text uploads only a few hundred bytes and bumps the decal revision—re-running shading passes without rebuilding programs or baking meshes.
- **Per-glyph packing and uniform spatial grid** — Each slot holds up to `SdfSurfaceTextLayout.MaxGlyphs` (`1024`) glyph quads drawn from a shared world-wide pool of `PoolEntries = 65,536` four-word entries (`2` entries per glyph: normalized `[-1, 1]` quad bounds in the paint box, packed top-left/bottom-right atlas UVs, RGBA8 ink + coverage, and `TintFlag`). Immediately after the glyph quads, `SdfSurfaceTextLayout.IndexedEntries` appends a compact uniform 2D grid sized to the mean glyph size (up to `256 × 256` cells with `CellSlack = 1/1024`, halving automatically if the index list would exceed 16-bit addressing).
- **Shade-time lookup** — `sdfSurfaceTextInk` (`shade/sdf-glyph-ink.hlsli`) hashes the hit's paint-box coordinates into a single grid cell and tests only the glyphs overlapping that cell, so shading cost scales with local glyph density rather than total string length. Where glyph quads overlap, the highest coverage wins.
- **Dirty-tracked templates and animated markup** — `WorldSurfaceTexts` parses each template once per document into literal runs and `WorldStateMirror` placeholder reads. When world state changes, only slots whose watched state cells moved are re-resolved and laid out. Marked-up text evaluates per-glyph channels (`TextGlyphChannel`: offset, scale, coverage, and tint; weight is not supported on this tier) at the presentation clock. Glyphs lying outside the paint box pack nothing.

### Analytic glyph ink filtering (`sdfGlyphInkCoverage`)

In traditional fragment shaders, the GPU runs pixels in 2×2 quads so text shaders can call implicit hardware derivatives (`ddx`, `ddy`, `fwidth`) to gauge how fast atlas UVs change across a pixel. Puck's `views` shading pass runs in **compute shaders** over binned tiles where no 2×2 pixel quads exist—and even emulated quad derivatives across triangle edges can diverge subtly between Direct3D 12 and Vulkan.

Puck therefore computes an **explicit analytic world-space pixel footprint** at every shaded hit from the camera projection and hit distance $t$:

$$\text{footprintDiameter} = \text{pixelFootprint} \cdot t, \qquad \text{pixelFootprint} = \frac{2 \tan(\text{fov}_y / 2)}{\text{extent}_y}$$

Both shade-time text tiers—`sdfSampleGlyphDecal` (`shade/sdf-environment.hlsli`) and `sdfSurfaceTextInk` (`shade/sdf-glyph-ink.hlsli`)—pass that footprint into the shared `sdfGlyphInkCoverage` kernel (`shade/sdf-glyph-ink.hlsli`):

1. **Bit-stable MSDF median decode** — `sdfGlyphSampleFieldMedian` performs manual 4-tap bilinear interpolation per RGB channel followed by `puckMsdfReconstruct` (`median(r, g, b)`), restoring sharp corners identically across Direct3D 12 and Vulkan (on a replicated single-channel atlas, the median matches alpha bit-for-bit).
2. **Analytic ramp width** — Converts the pixel's projected width in atlas texels (`footprintDiameter * texelsPerWorld`) into encoded distance-field units via `encodedPerTexel = (distanceRange > 0) ? (1 / distanceRange) : 1` (handling raw coverage atlases cleanly when `distanceRange == 0`):
   $$\text{aaHalf} = \operatorname{clamp}\!\left(0.5 \cdot \text{footprintDiameter} \cdot \text{texelsPerWorld} \cdot \text{encodedPerTexel},\; \text{SdfGlyphInkMinAa},\; 0.5\right)$$
   The floor `SdfGlyphInkMinAa = 0.03125` guarantees that 1:1 close-up text never collapses into a jagged 1-bit step.
3. **Smooth coverage threshold** — Returns `smoothstep(0.5 - aaHalf, 0.5 + aaHalf, encoded)`, keeping characters razor-sharp up close while softly anti-aliasing text viewed from afar or at steep grazing angles.

### Math text

Setting `math: true` on a `PalettePaintTextDocument` parses resolved text as lines of mathematical markup (`Puck.Text.MathMarkup`): characters map to glyphs, `{…}` groups subexpressions, `^` and `_` set superscripts and subscripts, and `\frac`, `\sqrt`, `\abs`, `\norm`, `\term`, `\color`, `\,`, and `\quad` construct structured notation.

`Puck.Text.MathLayout` typesets those trees into the exact same font atlas with no dedicated math shader: numerators, denominators, and scripts scale down cleanly, parentheses stretch vertically to wrap their contents, and fraction rules, radical overbars, and absolute-value or norm bars emit as standard glyph quads stretching the interior of a hyphen or vertical-bar cell along its stroke axis.

Lines beginning with `@` are directives expanded by `WorldMathText`:

| Directive | Purpose |
|---|---|
| `@formula <reference> [equation\|values\|steps\|terms\|meaning]` | Imports one of Puck's own field formulas (`shape:*` or `blend:*`) lowered directly from `SdfFieldFormulas` via `SdfFormulaTypesetting`—ensuring displayed equations always match the exact arithmetic the GPU kernels and CPU evaluator run. |
| `@value <term> <number> [unit]` | Substitutes a live value into the `values` view and appends it to `terms` lines. |
| `@select <index\|term>` | Highlights a term everywhere it appears (by zero-based term index in the first formula or by name; negative index clears selection). |
| `@meaning <term> <text>` | Supplies the human-readable description shown after the term's symbol in `terms` and `meaning` views (terms without a meaning show their identifier name). |
| `@color highlight\|live\|quiet <#hex>` | Overrides the default ink colors for highlighted terms (`#FFB347`), live values (`#7FE0D0`), and quiet descriptions (`#A9B4C2`). |

Math text lays out from the paint box's top-left corner, scaling down any line wider than the box to fit. Setting `pitch: true` locks lines to a uniform vertical pitch so they align cleanly with interactive pointer rows, and `scroll` (a template resolving to a fraction in `[0, 1]`) shifts overflow upward out of the clipped box. The standard world's learn panel (`worlds/standard/learn-panel.puck`) exercises this pipeline end-to-end, and the `world.texts` console command inspects every laid-out math slot's formulas, live values, scroll state, and glyph count.

## Layout and determinism

Font selection, atlas identity, and glyph metrics are explicit input data—never rely on ambient OS fonts for deterministic replay:

- Document-authored fonts must be referenced relative to the document, content-pinned, and subset to declared Unicode scalar ranges. Pre-baked assets should record their source license and generation parameters.
- The current layout path maps one Unicode scalar at a time. Atlas tables preserve source glyph IDs and support glyph-ID-only rows so upstream shaping can add GSUB substitution closures without breaking the atlas contract.
- The generator emits directly mapped glyphs only: GSUB ligatures and complex shaping, bidirectional (BiDi) reordering, mark/cluster positioning, font fallback chains, WOFF/WOFF2 inputs, color fonts, and authored CFF2 variation axes are not implemented.

## Choosing a tier

| Requirement | Recommended tier |
|---|---|
| Engraved, embossed, or silhouetted 3D lettering composed in the distance field | `Glyph` geometry (`SdfProgramBuilder.Text`) |
| Dense, crisp reading text on a display surface | `GlyphDecal` on a `ScreenSlab` |
| State-driven lettering or live math formulas on a lit, shadowed part surface | Surface text paint (`PalettePaintTextDocument`) |
| Emulator output or arbitrary pixel framebuffer | Screen source |
| Complex script shaping (Arabic, Indic, ligatures, BiDi) | Shape text upstream into glyph runs before building SDF content |

Validate atlas and text changes with a deterministic fixture, an absent-atlas fallback check (confirming quad fallback safety), cross-backend image parity on Direct3D 12 and Vulkan, and both close-up and minified camera views.

## Related articles

- [Text layout and distance-field font atlases — Generation options and glyph selection](../../reference/text.md#generation-options-and-glyph-selection) — `Puck.Text` generator options, contour resolution, and catalog limits.
- [Materials and primitives](materials-and-primitives.md) — `Glyph` reinterpreted lane contract, screen frames, and material bands.
- [Mesh baking and residency](mesh-baking-and-residency.md) — tier replacement rules and mesh bake caching.
- [Motion and views](motion-and-views.md) — diegetic screens and analytic screen-image filtering.
- [`Puck.Text` README](../../../src/Puck.Text/README.md) — font atlas generation and layout APIs.
