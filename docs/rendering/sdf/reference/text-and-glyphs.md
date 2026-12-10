# Text and glyphs

Puck supports three text tiers with different correctness requirements:
marchable glyph geometry, a display's glyph decal, and surface text a paint
draws. All use the shared glyph atlas, but they consume different
representations of the data.

## The glyph atlas

`SdfGlyphAtlas` carries the one packed RGBA image the SDF engine binds.
`Puck.Text` keeps each logical font's metrics and glyph rectangles in a
`PackedFontAtlasCatalog`, with every rectangle remapped into that image.
A glyph instruction holds only its cell's UVs, so a program carries the content
identity of the image its glyphs sample (`SdfProgram.GlyphAtlas`, from
`FontAtlasImageData.ContentHash`), and every baked group holding a glyph keys its
geometry by it: new pixels under the same UVs bake the text again. One image binds
for a program, so `SdfProgramBuilder.Glyph` refuses glyphs of two atlas images in
one builder; pack both fonts into one catalog instead.

`ManagedFontAtlasGenerator` is the production in-process source for author-provided
OpenType fonts and collections. Puck reads Unicode mappings, metrics, simple and
composite TrueType quadratic outlines, and CFF/CFF2 Type 2 cubic charstrings. It
packs per-glyph rectangles in shelves and evaluates a multi-channel signed-distance representation from
the outlines. The RGB median reconstructs sharp corners for coverage; neither
the median nor filtering should be treated as an exact or universally
1-Lipschitz marchable distance.
The generator resolves overlapping contours into filled boundaries before
coloring; its approximation and refusal limits are documented in
[the text reference](../../../reference/text.md#generation-options-and-glyph-selection).
World and CLI authors can select a zero-based TTC/OTC face; CFF2 variable outlines
currently use default design coordinates. Pair kerning is flattened from GPOS pair
positioning (the `kern` feature, PairPos formats 1 and 2, extension lookups included)
or, when GPOS yields none, the legacy horizontal `kern` table; contextual positioning
is not read. Pre-baked MTSDF atlases remain valid for fixed engine UI.

Coverage-only images are suitable for decals, not for marchable geometry. The
managed outline generator is the supported path for generated glyph fields.

The render node uploads an atlas when its immutable catalog reference changes.
Consequently, loading or reloading a world can replace or remove its font set
without rebuilding the SDF engine; unchanged frames do not repeat the upload.

## Marchable geometry

`SdfProgramBuilder.Text` uses `Puck.Text.TextLayout`, then emits a transformed
`Glyph` segment for each character. The shape stores packed atlas coordinates,
world dimensions, extrusion depth, the atlas-to-world distance scale, and a
sampling correction in `Data1.w`.
Layout options ride `TextLayoutOptions` (greedy wrap width, block alignment,
tracking, line-height scale), and a `dynamicSlot` argument prefixes each glyph
chain with `TransformDynamic`, so a whole run follows a dynamic transform's
per-frame pose—how World's replay stamp pool moves lettering with an
animated, inhabited, or attached placement while frame replay moves the
shapes.

The host computes a reciprocal derivative bound from the immutable decoded atlas
pixels and the actual unorm16-packed UV span divided by the cell's world size.
This includes quantization, bilinear filtering, and stretched cells; metadata-only
atlases use the worst-case RGBA8 slope. The shader applies this correction only
to the sampled alpha term, then takes its maximum with the exact cell-box field
and extrudes it. The correction bounds the reconstructed field's slope; it does
not restore the exact source outline or remove approximation error. The uploaded
pixels and dimensions must be those used to build the glyph instructions.

The shader samples the alpha distance only near the glyph's bounding quad. Far
from the surface it returns the conservative quad field, which keeps culling
and marching safe. Glyph geometry can be unioned, subtracted, embossed, or
engraved like other shapes.

### The lettering stroke rule

A baked glyph never loses a stroke at the tier it is drawn at. A run asks the
bake for a third of its thinnest stroke and its half relief
(`SdfProgramBuilder.GlyphDetail`), and a group whose tier cell
(`SdfMeshTier.Cell`) is coarser than that, because the view is far or the mesh
region's budget raised the detail bias, would otherwise lose strokes and faces
between samples. The bake kernel thickens each glyph instead (`sdfGlyph`): its
thinnest stroke, `SdfProgram.GlyphStroke` distance scales wide
(`GlyphStrokeEms` ems of its atlas), widens toward `GlyphThickenCells` cells,
and its relief rises to one cell. The widening reaches at most
`GlyphWidenShare` of the atlas's distance band (half its distance range, past
which the encoded field saturates). Where the stroke still spans fewer than
`GlyphHoldCells` cells, so a lattice line across it could miss it, the tier
cannot draw the letter, and it is left out: the field stands at least a cell
clear of the glyph's box, so that tier meshes the face the text sits on, blank.
Text reads bolder as it coarsens and is absent where letters are a few cells
tall, rather than breaking into fragments or standing as dark blocks proud of
the face; the group's finer tiers draw it once their cell holds the strokes,
and a coarser replacement that meshes nothing leaves the finer mesh drawing
(`SdfMeshPathBake`'s replacement rule). At the tier a run declares, or finer,
nothing changes.

Every lattice of a group carries the group's cell and stroke
(`SdfMeshBakeRequest.Glyphs`, written through the one request door
`RequestOf`), so coarse samples, fine samples, gradient taps and material reads
sample one field, and the group's box grows by the cell to hold the raised
relief (`SdfMeshBakeGroup.GlyphCell`). The stroke is a program fact keyed into
every glyph group's geometry beside the atlas identity. A program laying out
fonts of different em-to-range ratios takes the least, so a font with thicker
strokes per distance scale is thickened a little more than it needs.

Do not march the median of RGB channels. Median reconstruction is continuous
enough for coverage but is not guaranteed to be a conservative signed-distance
field at channel conflicts.

The fixed-grid overlay pack is a separate consumer: it accepts only equal-sized,
integer-aligned cells contained in the image and explicitly refuses variable-cell
atlases. Generated proportional text uses the layout-based path.

## Glyph decals

`GlyphDecal` samples text during shading on a `ScreenSlab`. It is intended for
dense labels and reading text where adding one geometry segment per glyph would
be wasteful. Decals do not participate in the distance field and therefore
cannot carve or cast geometric silhouettes. World documents author this tier as
a screen source (`{"$type": "text", ...}` on a `screens[]` row or a placement's
creation-face override): the frame source bakes the lines into per-cell words
against the packed catalog and the engine change-detects the upload
(`SetScreenDecal`).

Keep the carrier surface and decal frame aligned. Coplanar glyph geometry and a
slab should not be used as a substitute for decals because coincident zero sets
produce unstable material ownership.

## Surface text

A text paint draws lettering on its material's surface at the hit: the albedo
takes the paint's colour inside a glyph, so the lettering is lit, shadowed and
weathered as the surface is, where a decal is a display's own picture. It never
enters the field or the bake. A world document authors it as a palette paint's
`text` facet (`PalettePaintTextDocument`); a paint parented to a shape rides
that shape's motion.

The paint names a surface text slot (`SdfPaint.Text`, at most
`SdfSurfaceTextLayout.MaxTexts` a world), and the slot's glyphs come from the
frame source's `ISdfSurfaceTexts`, which versions each slot: the tables write
a slot only when its version moved (`SdfWorldTables.SyncSurfaceTexts`), so a
frame on which no text changed writes none. The glyphs are a run of glyph quads laid out by
`Puck.Text.TextLayout` in the paint's bound box, each a rectangle of the box,
an atlas cell and an ink (`SdfSurfaceTextLayout` states the packing). The slots
follow the screens' descriptors in the decal buffer, so a text change uploads a
few hundred bytes and moves the decal revision, which re-renders the shading
passes and nothing else. `sdfSurfaceTextInk` (`shade/sdf-glyph-ink.hlsli`)
tests the hit against each quad and samples the one it lies in through the same
coverage and pixel-footprint antialiasing the decal uses
(`sdfGlyphInkCoverage`).

`WorldSurfaceTexts` supplies the boot world's slots: it parses each template
once a document into its literal runs and the mirror slots its placeholders
read, and when the mirror moves it resolves and lays out again only the slots
whose placeholders' cells moved, so a move costs the texts it reaches rather
than the world's texts. It resolves a marked-up text's per-glyph
channel (`TextGlyphChannel`: offset, scale, coverage and tint) at the
presentation clock. `WorldPresentationManifest.SurfaceTexts` assigns the slots,
one per distinct text paint in document order, and both the emitted program and
the glyph supply read that one list. A glyph quad is its laid-out plane
rectangle, so a layout may size and stretch a glyph freely, and a glyph wholly
outside the paint's box packs nothing.

### Math text

A text paint with `math: true` reads its resolved text as lines of math markup
(`Puck.Text.MathMarkup`): characters stand for their glyphs, `{…}` groups,
`^` and `_` raise and lower, and `\frac`, `\sqrt`, `\abs`, `\norm`, `\term`,
`\color`, `\,` and `\quad` build the rest. `Puck.Text.MathLayout` sets it in
the same font atlas: a fraction's parts a size smaller over a rule on the math
axis, a root under a rule, bars about an absolute value or a norm, scripts a
size smaller, parentheses stretched over what they enclose. A rule or a bar is
a glyph quad too, the interior of the hyphen's or the vertical bar's atlas cell
where the field changes across the stroke alone, stretched along it, so maths
draws through the surface text tier with no shader of its own.

A line that starts with `@` is a directive (`WorldMathText`): `@formula
<reference> [equation|values|steps|terms|meaning]` brings in one of the
engine's own field formulas, typeset from the formula tree every reader lowers
(`SdfFormulaTypesetting`, [the decision](../../../decisions/rendering.md#the-maths-a-screen-shows-is-the-engines-own-formula-tree)),
`@value <term> <number>` writes a term's live value into the `values` line,
`@select <row|term>` highlights a term wherever it appears, `@meaning <term>
<text>` says what it means in the `terms` lines (written after the term's symbol
as given, so it never repeats the symbol; a term with no meaning shows its
name), and `@color` sets their inks.
A math text is set from its box's top-left corner, a line wider than the box
set smaller to fit it; `pitch: true` stands its lines exactly one step apart so
they fall on a pointer region's rows, and `scroll` (a template resolving to a
share in 0..1) moves that share of its overflow up out of the box, which clips
it. The standard's learn panel (`worlds/standard/learn-panel.puck`) is the
worked use, and `world.texts` reads back each math text as it was last laid
out.

## Layout and determinism

Font selection, atlas identity, and glyph metrics are input data. Do not depend
on an ambient system font for a deterministic replay. Document-authored fonts
must be relative to the document, content-pinned, and subset to declared Unicode
scalar ranges. Pre-baked assets should record their source license and generation
settings.

The current layout path maps one Unicode scalar at a time. Atlas rows retain the
source glyph identifier, and the model permits glyph-ID-only rows, so a future
generator can include a GSUB substitution closure without changing the atlas
contract. Today's generator includes only directly mapped glyphs. GSUB,
bidirectional reordering, script mark positioning, cluster positioning, and
fallback-chain selection still require an explicit shaping/fallback layer.
WOFF/WOFF2 and color-font inputs, and authored CFF2 variation axes, are not
implemented.

## Choosing a tier

| Requirement | Use |
|---|---|
| Engraving, embossing, silhouette, or field composition | `Glyph` geometry |
| Dense labels on a known surface | `GlyphDecal` |
| Lettering on a part's surface that follows state and is lit as the surface | a text paint (surface text) |
| Emulator or arbitrary framebuffer content | Screen source |
| Rich script shaping | Shape text before building SDF content |

Validate atlas changes with a deterministic fixture, absent-atlas fallback,
cross-backend image parity, and both near and minified views.
