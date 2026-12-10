# Research: a game's phone presentation, from a second family

A research record for [the web and phone plan](../web-and-phone.md): the Codex researcher's answer to the presentation
brief, the second family's half of the round beside [the code reading](research-presentation-code.md). It is a
snapshot of the code it read and loses to the decision and the code. Its citations name the lines it read; recheck
them before acting on one.

## Recommendation

Author each game's phone presentation as a `.puck` module beside its station module, with a portrait-first layout
bound to the same table state and seat actions. Run the retained UI tree, layout, focus and hit-testing in shared C#
compiled to WebAssembly. On the web, draw its output with Canvas 2D and expose its controls through semantic HTML.
Derive card and piece images from the station's creations and publish them as cache entries. Crazy Eights then gets a
complete phone interface, and chess and Klondike the same path to play (`docs/plans/web-and-phone.md`,
`docs/decisions/ui.md`'s one tree).

## Authoring and the shared look

Crazy Eights needs a per-seat root with safe area and scale, row, column and stack layout with clipping, a keyed
collection for the hand, state-bound text and images, and buttons with focus, hit-testing, release cancellation,
labels and announcements. The hand lies within thumb reach, the stock and discard above it, the opponents' counts and
scores compact, and a suit picker appears when the rules ask for one; drag can come later. The retained tree and its
interaction are planned work in the UI plan's steps 3 and 4.

The hand binds to `crazyEightsHeld<s>Of` and the other seats to their disclosed `crazyEightsHand<s>Of` views; the
discard, stock count, turn and scores are read from the table; `play`, `draw`, `pass` and `suit` go through the seat's
sealed inbox (`crazyEightsAct<s>Of`). A presentation that highlights legal cards exposes the existing
`crazyEightsMayPlay` predicate through the authored rules rather than computing legality itself. Touch feedback is
immediate and the authority decides whether the move applies. `BrowserTable` already composes disclosure for the
recipient and submits through `WorldServer`, so the plan's statement that the browser lacks `Puck.World.Server` is
stale.

The standard's palette, seat inks, typography and creation references are shared as authored data. The glass already
expresses its look in rounded fills, rings and state-bound lettering (`worlds/standard/game-station.puck`'s
`gameStationPlaces` and `gameStationLook`, `worlds/standard/architecture.puck`'s face paints); those primitives map to
the UI's paint commands, the colours apply through semantic theme roles with a usable neutral default and the player's
preferences last, and the phone authors its own geometry.

## Layout, input and browser drawing

Canvas 2D plus semantic HTML is the first renderer. Puck owns logical rectangles, clips, text layout through
`Puck.Text` and pointer routing; TypeScript forwards viewport and input events and consumes batched paint and semantics
updates, drawing device-scaled with the standard font while `Puck.Text` decides wrapping and positions. Stable node ids,
roles, labels, focus and status are projected into native HTML controls from the first slice. The surface repaints on
changes and animation deadlines. Touch-to-feedback and a worker round trip are measured apart from the authority's
acknowledgement. World Studio already gives the portal a worker-backed engine boundary, and the export surface speaks
JSON strings ([MDN on canvas accessibility](https://developer.mozilla.org/en-US/docs/Web/HTML/Reference/Elements/canvas#accessibility)).

DOM-only drawing offers native text and accessibility with little renderer code, though Puck still supplies positions
and clips. WebGL or WebGPU batch dense animated draws and real depth, at the cost of shaders, buffers, text rendering and
device handling. For a mostly still table the small Canvas 2D adapter comes first, with battery use measured. The game
runtime is lazy-loaded and cached by content identity; the engine transfer is recorded at 12.9 MB Brotli, before game
art.

## From creation to page

- **Images first.** Reuse the CPU bake and `MeshRaster` behind `puck mesh preview` to publish clean, transparent,
  face-on card images and an authored fixed view of each chess piece, keyed by creation, palette, view, resolution and
  derivation code, regenerated on a miss and counted, any local fallback deriving only what it needs. The preview's
  diagnostic PNGs carry palette lighting and omit paints, insets and wear, so fidelity and clean asset output need work.
  `world.screenshot` captures a composed frame as a gallery reference.
- **Meshes when the presentation needs moving viewpoints or physical pieces.** Puck already bakes and rasterises meshes
  and release tooling fetches verified backend cache sets; a browser would still need a mesh delivery format, material
  handling, GPU uploads and a renderer.
- **SDF evaluation belongs in the bake.** Per-pixel evaluation in a shader needs a browser evaluator and scales with
  pixels, march steps and program cost; the native renderer already moved that work out of the frame.

## What shipped products teach

- **Chess and solitaire.** Chess.com supports tap-to-select and drag on mobile
  ([Chess.com](https://support.chess.com/en/articles/8708726-how-do-i-make-moves-in-live-chess)); Lichess documents
  touch exploration with spoken square and piece names ([Lichess](https://lichess.org/page/blind-mode-tutorial));
  MobilityWare supports tap or drag, portrait and landscape, and handedness settings
  ([MobilityWare](https://apps.apple.com/us/app/solitaire-by-mobilityware/id1556715867)). Borrow clear tap actions,
  generous targets, announced selection and a visible destination where the game calls for one.
- **Flutter and Figma.** Flutter projects its canvas UI's semantics into HTML
  ([Flutter](https://docs.flutter.dev/ui/accessibility/web-accessibility)); Figma compiles its renderer to WebAssembly
  and moved its graphics backend from WebGL to WebGPU
  ([Figma](https://www.figma.com/blog/figma-rendering-powered-by-webgpu/)). Borrow the semantic projection and the
  backend boundary.
- **Jackbox.** Borrow joining a room from the browser by code and private actions on each phone, and keep the whole
  public table on the phone too, so a player takes every turn from that one screen
  ([Jackbox](https://www.jackboxgames.com/page/phone-party-games)).

## Open

The reference phone, viewport and latency bar are the owner's call. Still unknown: the cold time to a first playable
hand, touch and screen-reader behaviour on target phones, image fidelity at card size, and the cost of regenerating a
missing image.
