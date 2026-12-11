# Research: a game's phone presentation, from the code

A research record for [the web and phone plan](../web-and-phone.md): what Puck already holds for authoring a game's
phone-first presentation in `.puck` and drawing it in a browser, read from the code. It is one family's half of the
round; a second researcher answers the same brief independently, and the synthesis weighs both. It is a snapshot of
the code it read and loses to the decision and the code.

## Recommendation

1. **The phone presentation is a UI tree authored in `.puck`,** the one retained tree
   [the UI decisions](../../decisions/ui.md#one-tree-as-presentation) rule for every surface, so the website is that
   tree's first host rather than a second interface system. A card table needs a small subset of it: layout nodes, a
   runtime collection over a keyed row (a hand), text and images bound to state, buttons that dispatch the commands a
   seat would (inbox writes), and pointer hit-testing.
2. **Layout and hit-testing run in C# inside the engine,** which already runs in the tab, so the desktop and the web
   lay a tree out with one implementation; the page draws the laid-out geometry.
3. **The look is shared by reference, not copied.** The station's look records (`gameStationLook`, `consoleLook`,
   `plinthPalette`) and the deck's faces are the standard's data; the phone presentation names them as the station
   does.
4. **A card face reaches the page as an image derived from its creation** on the CPU, with the existing CPU bake and
   rasteriser moved to a shared home: published by the official build as a content-addressed derived object, and
   derived again by the browser engine on a miss.

## What exists

**The station's glass is already a 2D vector presentation.** Its consoles, buttons, status lines and chooser are
paints on creation materials: `faceFill` and `faceText` (`worlds/standard/architecture.puck`), `displayRing`, and
`gameStationChevron`'s rounded bars (`worlds/standard/game-station.puck`). Text and inks bind to state by template
(`$"{{state.gameStationStatus.{index}}}"`, and a pip's ink chosen by `state.gameStationBrowse.<i>` from its `inks`). That vocabulary (filled and
rounded rectangles, rings, bars and text, bound to rows) is the canvas command list the UI decisions name for custom
drawing: "rects, rounded rects, segments, polylines, rings, arcs, wedges, text, images and frames".

**Taps already resolve against authored regions.** A pointer surface (`WorldPointerSurface`) is a rectangle on a
placement's face with named regions, read in rules through `pointer(...)`. The game station resolves its own taps in
rules over a pick grid (`gameStationTargetAt` and the press rules). A phone presentation needs neither: its taps are
the player's own commands, which the UI decisions route as "the commands a key would" dispatch, here a cell write to
the seat's inbox that the authority judges like any other.

**The UI tree is designed and not built** ([the UI plan](../ui.md), steps 3 and 4): node kinds, flex layout, runtime
collections over keyed rows, per-seat roots, `.puck` authoring with expressions, headless layout and hit-testing
(`world.ui`). A phone card game is one of its first interactive slices.

**Text has one font and one library.** The standard ships Inter (`worlds/standard/fonts/inter-regular.ttf`), and
`Puck.Text` builds its glyph atlases. A browser can draw the same font file directly, so lettering matches the
station's without shipping an atlas.

**Card faces are geometry, not paints.** `worlds/standard/games/cards/faces.puck` builds every face from shapes (pips,
paths, court figures) on palette materials and uses no paints, so an image drawn from the geometry and palette alone
is the face as authored.

**A CPU path from a creation to an image exists, in the CLI.** `puck mesh preview` bakes a prototype's groups on the
CPU (`MeshCpuBake`, the CPU twin of the GPU bake kernels through `SdfFieldEvaluator`), scan-converts views
(`MeshRaster`) and writes PNGs (`Puck.Assets.PngEncoder`), lit by one light with palette albedo, paints omitted.
`MeshCpuBake` and `MeshRaster` live in `Puck.Cli.Worlds`; their inputs (`Puck.SdfVm`, `Puck.SignedDistance`) are
engine services, and the browser payload already carries `Puck.SignedDistance`.

**Puck has no web renderer.** The SDF renderer is HLSL on Direct3D 12 and Vulkan; nothing draws a creation in a
browser.

## The choices

**Where the presentation is defined.** Two shapes were weighed:

- A UI tree in `.puck` that the engine lays out and the page draws. It keeps the look and layout authored, as
  "authors rule" requires, makes the website the tree's first host, and forces the UI plan's steps 3 and 4.
- A hand-written page per game in TypeScript. It ships sooner, but puts a game's layout and look outside `.puck`, where
  no author can change it, and grows a second interface system beside the one the UI decisions rule. Rejected.

**Where layout runs.** In C# inside the engine (the tree's own layout, compiled to WebAssembly) rather than in
TypeScript, so one implementation serves the desktop, the web and the phone. The page receives laid-out geometry (each
node's rectangle, its paint commands, its hit region) and sends taps back.

**How the page draws.** Canvas 2D first: the command list is rectangles, rings, bars, text and images, which it draws
crisply at any device pixel ratio, with the browser's own text rendering of Inter. WebGPU earns its place when the phone
presentation shows 3D (a chess board at an angle, a card turning over), and arrives with a renderer that draws baked
meshes. DOM nodes were weighed for accessibility and set aside as the drawing surface; the tree's roles and labels (UI
decisions: "every interactive node has a role and a label") are mirrored into an accessibility layer instead.

**How a creation reaches the page.**

- Images derived on the CPU from the creation: faithful for flat, paintless creations such as card faces; cheap on a
  phone once derived; computable at build time and, on a miss, by the browser engine itself, which a derived product
  needs ([decision](../../decisions/engine-design.md#a-derived-product-is-a-cache-never-the-truth)).
- Baked meshes drawn with WebGPU: faithful in 3D, needs a web renderer.
- SDF programs evaluated in a shader: the station's own path, needs the SDF VM in WGSL and costs the most on a phone.

The first serves the card games now. The chess set (3D figures) reads well as images from a fixed three-quarter view
for a phone-first board, and moves to meshes when a WebGPU renderer exists.

## Costs and risks

- The UI tree is real engine work: node kinds, layout, collections, bindings and commands, with the desktop renderer
  following. The card table slice bounds it.
- Moving `MeshCpuBake` and `MeshRaster` out of the CLI into an engine-services home is a move, not new code. Their cost
  in WebAssembly on a phone is unmeasured: 52 faces derived at once on a cold cache could take seconds, which the build's
  published images avoid in the common case.
- An image drawn with one light and palette albedo loses a material's emissive glow and gloss. The faces are matte
  print on a slab, so little is lost for cards; a glowing chess trim is.

## From memory, not sourced here

Phone-first card and board apps share a few habits: portrait layout with the player's hand along the bottom edge in
thumb reach, a tap that plays a card to its one legal destination (the solitaire "smart move"), drag as the second way
in, large targets, and the opponent's state compact at the top (lichess puts the player's clock under the board and the
opponent's over it). Party games that use phones as controllers keep each player's hidden hand on their own device and
the public table on the shared screen. Products that draw with their own renderer in a browser (Flutter's CanvasKit,
Figma) pay a large first download for exact control of every pixel. None of these was checked against a source in this
round.
