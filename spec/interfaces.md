# Interfaces

One Puck module describes an interface. From that module the same command makes a page of HTML and CSS, a live page, a
web component, a canvas program, and a world that draws with the graphics card in a browser or natively. No target has a
source of its own.

- Examples: [the shelf](../examples/guide/interface/shelf.puck), a live page, and
  [settings](../examples/guide/interface/settings.puck), one with every kind of control.
  [About](../examples/guide/interface/about.puck) is a page without a program, and
  [Amount](../examples/guide/interface/amount.puck) a web component. [Notice](../examples/guide/interface/notice.puck)
  has something come and go with an animation.
- In use: the [page of the web player](../src/host/web/panel/panel.puck), the
  [upload form](../examples/guide/page/upload_form.puck), the [code editor](../src/editor/README.md), and the
  [signs](../worlds/gloves/signs.puck) of the world `gloves`.
- Code: [`src/std/interfaces`](../src/std/interfaces/parts.puck). Tool:
  [`tools/interfaces`](../tools/interfaces/interfaces.puck).

## 1. What an author writes

| Declaration | Meaning | Needed for |
|---|---|---|
| `enum Class` and `const styles: [Styles.Style; Class]` | The looks. A class without a style does not compile. The variant names become the class names in the CSS. | every interface |
| `fn view(ui, model)` | Builds the tree of parts from the model. It reads nothing else and keeps nothing. | every interface |
| `struct Model` | Everything that can change. | live interfaces |
| `enum Event` and `fn update(model, event, value)` | Everything that can happen, and what it does. `value` is the text of the field, or `on` for a checked box. | live interfaces |
| `const page: HtmlTexts.Document` | Title, language and description of the page, its icon, and its own script if it has one. | pages |
| `const theme: Styles.Theme` | Colors by day and by night, and the font families. | optional |
| `const keyframes: [Styles.Keyframe]` | The moments of its animations, which a style names by their numbers ([`Keyframe`](../src/std/interfaces/styles.puck)). | optional |
| `fn begin(model)` | Runs once, before the first tree. | optional |
| a parameter `do: &Requests.Wants(Event)` of `update` and `begin` | What takes time: `do.after(2000, .hide)` and `do.load("prices.txt", .came, .failed)`. The answer is an event like any other. | timers and loading |
| `fn hear_<name>(model, …)` | What the surrounding page can tell the program: `page.tell('<name>', …)`. With a parameter `do` like that of `update` it can request an event. | optional |
| `const nodes: u32` and `const bytes: u32`, exported | The parts and bytes of text in the largest tree, if it needs more than the usual ones. | optional |
| `struct Said` with a member `what`, and `fn says(event, model, say)` | What the surrounding page hears: an event named by `what`, whose `detail` has the other members. | optional |
| `struct Attributes` and `fn given(model, attributes)` | The attributes of the element. Each is a property too. | web components |
| `fn form_value(model, to)` | What a form sends for the element. | web components |

`view` without a `model` parameter is a static interface. Its page has no script, and an event in it is an error.

`update` is a function of its arguments, so the same events lead to the same model. `Model` begins with the values that
its members have in the source. On a page its memory begins as zeros, so a member cannot be a `?` whose `none` is not
zero: number the variants of such an enum from 1. The tool says so where it matters.

The view must describe *what* a part is: a heading, a button, a list. Appearance comes only from its class. That is what
lets one tree become good HTML as well as a picture.

## 2. Targets

```
interfaces <module.puck> [--out <folder>] [--letters <font.ttf>] [--tag <name-of-element>] [--puckc <compiler>]
```

| Target | Files | What runs | Memory and layout |
|---|---|---|---|
| Static page | `index.html`, `<name>.css` | nothing | browser |
| Live page | the same, `<name>.wasm`, `<name>.js`, `interface.js` | `update`, `view` and the comparison of two trees | browser |
| Web component | `part.html`, `<name>.css`, `<name>.wasm`, `<name>.js`, `<name>.d.ts` | the same, once per element | browser |
| Canvas | `<name>_canvas.wasm`, `canvas.js` | all of it: layout, input and painting on the CPU | Puck |
| World | `made/<name>_world.puck` | all of it, drawn with one instanced pass, alone or over the picture of a game | Puck |
| Picture | `<name>.png` | the painter, natively | Puck |

The canvas, the world and the picture need `--letters`, because Puck measures and draws text with a baked font. The page
then loads the same font file, so all targets measure the same letters.

**Which target to choose.** Use a page for anything that people read, search, translate, or use with a screen reader.
Use a world for an interface inside a game. Use the canvas only where a page cannot go. The canvas contains the page
itself as elements that nobody sees, and both have one model: a screen reader reads those elements, Tab moves through
them, and a press on one changes the picture. Browser search, translation and selection by the browser do not work
there.

**How large.** A tree holds up to 16,384 parts and 1 MiB of text. The page writer and native painter allocate the tree
from the program's memory. The canvas holds it in linear memory. For layout, `ScreenRooms.open` takes a `Memory.Source`
and reports how many parts fit on refusal. A world keeps `Screens.Room` in its state and builds the tree on its stack.
Its budget and stack limit still apply. The counts of words, lanes and drawing marks also bound what can be drawn:
where a player's window needs more of them, a world and a canvas show as many parts as fit, each whole, and an open
dialog before the page behind it. No window stops a world. The picture tool notes the common window sizes at which a
world leaves parts out. A world and a canvas move 64 animated parts at a time, and show those beyond them as at the end
of their animation.
The canvas draws
up to 8.3 million pixels, which is a 3840 × 2160 window, and enlarges a smaller picture beyond that.

**Mixing static and live.** A page is complete before its program arrives: it can be read, and its links and forms work.
The program builds its own first tree with the same `view` and changes nothing until an event. A static page can contain
live web components, each with its own model.

**In a game.** `made/<name>_world.puck` has two modules and a world that shows both. `<Name>World` is the interface. In a
world of your own, put it behind the modules that draw the game, with the three seats that it takes, and it draws over
them. `<Name>Ground` fills the window with the color of the page, which a game leaves out. The interface is laid out for
the window as it is, in CSS pixels as in a browser, and drawn in the pixels of the display. Where the system gives no
scale, as on a television, a display of 2,160 lines counts as one of 1,080 that is twice as fine. Under the mouse, parts
have their `hover`. Colors are those of the day or of the night as the player has chosen for the system, and those of the
night where nobody says. A gamepad steers: the cross or the left stick moves the focus to the next part that lies there,
the lowest button presses it, the right one does what Escape does, and the right stick scrolls.

**One loop.** [`DrawnPages`](../src/std/interfaces/drawnpages.puck) does for all that Puck draws what `LivePages` does for a
page: it keeps what lasts from one picture to the next, and knows in which order the tree, its layout, the input, `update`
and the drawing follow. A picture depends on the model, the window, the input and the time, and on nothing else. In a world
all four come with the tick, so a replay draws the same pictures.

## 3. A live page

1. The browser reports an event by the child numbers on the path to the element. The HTML therefore needs no ids or data
   attributes.
2. The program finds the event of that part or of the nearest ancestor that has one, and calls `update`. A key can have
   an event too (`on_key`), for the part that has the focus or one around it.
3. It builds the next tree and compares it with the last one ([`Patches`](../src/std/interfaces/patches.puck)). List
   items with a key keep their element when they move.
4. `interface.js` applies the resulting steps. It is about 890 lines and does not depend on the interface.

**What a part can tell besides its own event** (`on`, [`Telling`](../src/std/interfaces/parts.puck)): a key, alone or with
others held (`on_chord`), the selection in a field, which piece of a scrolled box shows, where the pointer rests, a click
with Ctrl or ⌘ held or with Alt held, and the begin and end of an input method's word. Places come in cells of the grid of
characters, so a program never computes with pixels. A part can also tell where it is
pressed and dragged, and count in parts of a cell, as the picture of a whole file in an editor does. It can tell that
somebody asks what can be done with it, by the other button of a mouse, a long press or the key for that (`.options`), and
the menu that the program then shows stands there. In a world a finger asks after half a second, and the mouse rests after 0.3. `details` can tell that they were opened, so that the program keeps
which ones are. What lies in shares of a box can tell where it is dragged to, in hundredths of that box (`.drag`). A field
can also give a text of the program to copying and cutting (`copies`), which tells of it. In the other direction a view states the selection of a field, scrolls a part into
view (`show_by`) and moves the focus (`focus_by`). The element names what it tells in the attribute `data-tells`.

**What survives a change.** Elements that stay are never replaced, so they keep their focus, selection and scroll
position, also where they change places. A field shows what the model says: if `update` rejects typed text, the field
gets the old text back, with the caret where it was. While an input method composes a word, nothing is written into its
field. What somebody typed, checked or opened in a part without an event stays until the program itself changes it.

**What belongs to others.** The script counts only the elements of the interface. Elements that a browser extension or a
translator puts between them change nothing. A `place` is an empty element with an id for the page to fill, and a `slot`
shows what stands between the tags of a component. Fields, forms and dialogs in there are not the interface's.

**When something goes wrong.** If a tree has no room, has two parts on the outside, or holds something that HTML would
put elsewhere, the page stays as it was and the console says why. The next good tree continues from there. A fault stops
the program: the page stays as it was, and a form with an address still sends itself.

**Security.** Text never becomes markup. Links, forms, pictures and loaded addresses take no scheme but `https`, `http`,
`mailto` and `tel`. A form without an address has `method="dialog"`, so that a browser never puts its fields into the
address of the page. The page needs no inline script or style. Under Trusted Types it needs the policy `puck`.

**Browsers.** The program needs 64-bit WebAssembly memory, which is what Puck emits: Chrome and Edge from 133, Firefox
from 134, Safari from 27.3. In an older one a live page can be read and its links and forms with an address work, but
nothing else does.

## 4. Parts and their elements

Each part becomes exactly one element. There are no wrappers.

| Part | Element | Notes |
|---|---|---|
| `page` | `body` | first part of a page |
| `header` `nav` `main` `footer` `section` `article` `aside` | the element of that name | `nav` takes a label |
| `group` | `div` | |
| `controls` | `div role="group"` with a label | |
| `form` | `form` | sends its event on Enter or a send button |
| `list` `steps` `item` | `ul` `ol` `li` | neither target shows markers; an item can have a key |
| `details` `summary` | the elements | the author's view decides only the first state |
| `dialog` | `dialog` | opens over everything while the view has it; Escape is its event |
| `menu` | `dialog` with `data-beside` | hangs at the part before it, darkens nothing, and a press outside is its event too and then goes on to what is there; `menu_over` lies over that part |
| `log` | `div role="log"` | shows its last line unless somebody scrolled up; [`Logs`](../src/std/interfaces/logs.puck) keeps the lines |
| `place` `slot` | `div id`, `slot` | filled by the page |
| `label` | `label` | around one control |
| `offers` `offer` | `div role="listbox"`, `div role="option"` | for the field with the focus, which keeps it: a screen reader reads the chosen offer through `aria-activedescendant` |
| `decoration` | `div aria-hidden="true"` | for what another part says already, such as colors behind a text field |
| `field` `area` | `input`, `textarea` | text, search, email, password, number, phone, address or code; an area of code can take Tab, and one with `is_read` is `readonly` and brings up no keyboard |
| `check` `choice` | `input type=checkbox/radio` | |
| `toggle` | `input type=checkbox role="switch"` | a track with a knob, for what takes effect at once |
| `pick` `option` | `select`, `option` | with `appearance: base-select`, where a browser has it, the open list has the colors of the theme |
| `range` `file` | `input type=range/file` | the program gets the name of a file, and the page the file |
| `heading` | `h1` to `h6` | the level is an argument |
| `paragraph` `passage` | `p` | a passage contains words and inline parts |
| `status` | `p role="status"` | screen readers announce its changes |
| `text` `words` `strong` `emphasis` `code` | `span`, text, `strong`, `em`, `code` | |
| `link` | `a` | |
| `button` `press_button` `send` | `button` | `is_chosen` becomes `aria-pressed`; `keys` shows the keys for it at its end and is `aria-keyshortcuts` |
| `image` `rule` `progress` | `img` with its size, `hr`, `progress` | |

`walk_by_arrows` has the arrow keys, Home and End move the focus through the rows of a part, and open and close the
`details` in it. A `menu` always does that.

A passage and a label hold only text and controls, a list only items, a pick only options, and a form no form. HTML
would move anything else to another place.

## 5. Layout and styles

The layout model is a subset of CSS, chosen so that every feature has one exact meaning on every target. A style that
means what a property of CSS means has its name, with `_` for `-`: `border_radius`, `max_width`, `justify_content`. One with
another name does something that CSS has no single property for, such as `flow`, `chosen` and `sign`.

| Feature | CSS | Drawn |
|---|---|---|
| `flow = .stack` | block layout | as in CSS, without margins |
| `.row` `.column`, `wraps`, `grow`, `is_rigid`, `justify_content`, `align_items`, `align_self` | flexbox | [CSS Flexbox 1, §9](https://www.w3.org/TR/css-flexbox-1/#layout-algorithm) |
| `.grid`, `columns`, `column_span`, `row_span` | grid with automatic placement | [CSS Grid 1, §8 and §11](https://www.w3.org/TR/css-grid-1/#algo-track-sizing) |
| `.layers` | one grid cell for all children, each over those before it | the same |
| `justify_items`, `justify_self` of a grid and of layers | the same | the same |
| `.shares` with `place_on(.share, …)` | the same, and `position: absolute` with a place and a size in percent | the same, with a line of one pixel between two |
| `.min_content` `.max_content` `.auto`, percentages | `min-content` `max-content` `auto` | [CSS Sizing 3](https://www.w3.org/TR/css-sizing-3/) |
| line breaks | the browser | [UAX #14](https://www.unicode.org/reports/tr14/) for the scripts without a dictionary |
| `overflow = .scroll_y` | `overflow: auto` | wheel, keys, and scrolling to the focused part |
| `hover` `active` `chosen` `disabled` | `:hover` `:active` the state attributes `:disabled` | the same order |
| `overflow = .scroll` | `overflow: auto` with room for both scroll bars | both ways, without bars |
| `place_on` with `Cells` | `position: absolute`, or a least size, in units of `ch` and `lh` | the same grid |
| `is_overlaid` `sticks` `wave` | invisible text over its picture, `position: sticky`, `text-decoration: wavy` | the same |
| `sign` `chosen_sign` of a [theme](../src/std/interfaces/signs.puck) | a mask over the color of the text | its lines and areas, sharp at every size |
| `sign_from` `sign_to` `is_sign_above` | `position: absolute`, a column | the sign lies over an end of the text, or stands above its middle |
| `is_sign_turning` | an animation, only without `prefers-reduced-motion` | the same turn in a second, drawn again with each picture |
| `sign_color`, and `sign` of a state | the background of the mask | the same |
| `arrow_from` of a `summary` | two pictures in the background, whose gray suits light and dark | the same arrow in the quiet color |
| `ruled` | `box-shadow: inset` | a line of one pixel along the bottom edge, which takes no room |
| a height in percent of the outermost part | the height of the window | the same |
| `transition` | `transition`, only without `prefers-reduced-motion` | the same curve, duration and condition, and as in [CSS Transitions 1](https://www.w3.org/TR/css-transitions-1/#reversing) a change that turns around takes only as long back as it came |
| `animation` with `keyframes` | `animation` and `@keyframes`, under the same condition. `x`, `y`, `scale` and `turn` become one `transform`. | [CSS Animations 1](https://www.w3.org/TR/css-animations-1/), for the part with all that is in it |
| `wide` `wider` | `@media (width >= …)`, `@container` in a component | the width of the window |
| `with_mouse` of `wide` and `wider` | `@media (pointer: fine)` | the same, as the window tells it |
| colors | custom properties with `light-dark()` | the theme; `Styles.within` gives a component the colors around it, as custom properties do by themselves |

All boxes include their padding and border (`border-box`). Lengths are rounded to 1/64 pixel, the unit that Chrome uses.

**What a drawn page needs beside the picture** ([`Gestures`](../src/std/interfaces/gestures.puck),
[`Requests`](../src/std/interfaces/requests.puck)). A program that draws a page itself, as the [app](../src/app/README.md)
does, gives `Gestures` the fingers and keys. What comes back is the event, where the caret is, a link to follow, a text to
copy and the part that wants a file. `tell` gives what parts ask to hear beside their own event, and `Requests.first_due`
says when the next delayed event is due, so that the program can sleep until then. `Drawings.Drawing.over` says from which
mark on a dialog lies over the page, for a page within a page. `Faces.offset` lets pages have other fonts of one set.

**Left out on purpose:**

- *Margins.* A parent spaces its children with `gap` and `padding`, so margins never collapse.
- *Visual reordering* (`order`, reversed rows). Reading order, Tab order and visual order are always the same.
- *States that change sizes.* A `Look` holds only paint, so nothing moves under the pointer and hover needs no layout.
- *Selectors.* A class belongs to one part. The generated sheet has no specificity conflicts.
- *Floats, tables, free absolute positions, writing modes, `calc()`.* `layers` covers overlays, with
  `justify_self` and `align_self` for where a part stands in them, and `place_on` for a place on the grid of a monospaced font.

**Checked at build time** ([`Reviews`](../src/std/interfaces/reviews.puck)). The tool refuses to write a page with a
control without a name, a field without a label, a missing or second `h1`, a skipped heading level, an unsafe link, text
whose contrast is below WCAG AA by day or by night, or a construct that a browser would lay out differently from Puck. A
live view is checked in its first state. It also names what a browser accepts and then does not show: a label for
nothing or for two fields, buttons to choose from without a common name, a send button outside a form, a picture without
a size, a value outside its range, and similar mistakes. [`Reviews`](../src/std/interfaces/reviews.puck) lists them all.

## 6. What clean output means

- One element per part, with the semantic element of that part.
- Class names are the author's names. One rule per class, with nested states and widths.
- No ids except those of a `place`, and no inline styles or generated hashes. Data attributes exist only on parts that
  use the features of an editor: `data-tells`, `data-at` for a place on the grid, `data-shows`, `data-focuses` and
  `data-leaves-focus`.
- A component comes with its content in a declarative shadow root, so it can be read before its program is there.
- Rules for elements and colors that a static page does not use are left out.
- A static page has no script. The script of a live page is two lines.
- The output passes the [Nu HTML checker](https://validator.github.io/validator/) for HTML and CSS without a message,
  except that it does not know the standard property `container-type` of a component yet.

## 7. How agreement is checked

| Claim | Check | Result |
|---|---|---|
| Puck's layout is the browser's | 565 layouts measured in Chrome, from the test data of [Taffy](https://github.com/DioxusLabs/taffy), that use only features listed above. They stay outside the repository. | 563 agree. The other two are named in §9. |
| Lines break where a browser breaks them | ICU 74 on 2,704 lines of prose and 20,000 random lines of difficult characters | prose: all agree; random: 3 differ, where a currency sign stands before a bracket with a point in it |
| An animation is where a browser has it | a trial whose seven animations stand at some place of an hour, as a world, a canvas and a page in Chromium 158, and seven timing functions at five times each | 0.15 % of the pixels differ by more than 32 of 255, and the functions by less than 0.0001 |
| Texts are as on the page | six texts in Inter with many pairs that it kerns, from 12 to 48 pixels high, wrapped and in a field, as a world and as a page in Chromium 158; and the distance of every pair of the 222 characters | 0.11 % of the pixels differ by more than 32 of 255; 49,168 of 49,284 pairs are the same, and the others have a dagger |
| A world shows what the page shows | the settings example in a window of Linux with a card in software, and its page in Chromium 158: at rest, under the mouse and typed into, at 1, 1.5 and 2 pixels for each of CSS | at most 1 % of the pixels differ by more than 32 of 255, and 0.2 % at 1 and at rest: at the edges of letters and in the controls that a browser draws by itself |
| Native and WebAssembly draw the same | the world with both kinds of ticks, and the canvas program against the native painter | every pixel is the same |
| A whole page agrees with the reader's own browser | the comparison page: every part of two pages at 25 widths | runs in the browser that opens it |
| The layout stays as it was when it agreed with Chrome | 240 generated pages with a recorded sum of all places | all pass |
| Every module does what it says | examples and properties beside the code, in the interpreter and as native code | all pass |
| A live page always shows its tree | 1,500 random trees one after the other with keys, moves and every kind of part, against the same tree written whole. Outside the repository. | all are the same |
| The tests notice a mistake | `puckc mutate` on the trees, patches, live pages, effects | every mutation that can be compared is found |

The `visits` group runs the web player panel in headless Chrome with a fresh profile. The [visit](../tests/pagevisits/visits.mjs)
checks edits, a compiler command and the bytes kept after a failed save. The 565 layout comparisons use Chrome
measurements taken for Taffy.

## 8. Cost

The shelf has 74 parts, 149 words and 504 drawn marks. Lowest of 2,000 runs, native, on one shared cloud core:

| Step | Time |
|---|---|
| Build the tree | 0.8 µs |
| Styles, text measurement, line breaks and layout | 57 µs, of which layout 19 µs |
| Make the list of marks | 65 µs |
| Write the HTML | 8 µs |
| Paint 1280 × 800 on the CPU | 30 ms native, 58 ms as WebAssembly |

| File of the shelf | Bytes | Compressed (gzip) |
|---|---|---|
| HTML | 4,489 | 1,100 |
| CSS | 6,800 | 1,900 |
| Program | 48,117 | 19,300 |
| `interface.js`, not minified | 34,608 | 11,900 |
| Canvas program, with its font | 363,654 | 141,500 |

The page of the web player loads about 39 KB compressed (100 KB raw across `index.html`, `panel.css`, `panel.js`,
`panel.wasm` and `interface.js`), beside a compiler of 13 MB. Its interface is a [module](../src/host/web/panel/panel.puck)
of Puck, which also carries its styles and its keyboard. An author also loads the
[editor](../src/editor/README.md), 119 KB compressed (279 KB raw).

A world skips its work in ticks without input or motion.

## 9. What is not there yet

Two layouts of 565 differ: the width that a wrapping row with several items asks for when none of them grows, and `fr`
tracks that add up to less than 1 beside a track that the item does not span.

- **Drawn text:** regular and optional bold baked fonts (`--letters` and `--bold-letters`); without a bold cut, bold is
  thickened synthetically, and emphasis is slanted by the painter. Letters are kerned as the font says, as the page with the same file kerns them. No ligatures, right-to-left text, combining
  marks, Thai, or Chinese and Japanese fonts. Pages have all of these.
- **Drawn images:** PNG images (`Pngs.read`) are drawn with bilinear sampling, rounded corners, borders and opacity
  (`Drawings.Sort.picture`). The three drawn targets use the same baked pixels. The tool reads the first view
  and any additional paths supplied by `--image`. An unlisted image in a later view gets an outline. Worlds lack runtime image loading and read-only GPU textures, so baked
  image pixels sit in `state` beside the font.
- **Drawn list markers:** pages hide theirs too, so that both agree. An author writes numbers as text.
- **Worlds:** on Linux without a desktop that answers for its settings, no system says whether the player wants light or dark colors, so they are those of the night there.
  A world cannot open a link or load an address: `do.load` fails there at once. The GPU blends in linear
  light and a browser in sRGB. Each mark knows the color under it ([`ink`](../src/std/interfaces/drawings.puck)), so text and what is see-through look as on a page, but
  not where that is no single color, as over the picture of a game. A shader reads no constant table of more than 256 numbers, so the font data lies
  in the state of the world and each pass that reads it needs snapshots.
- **Animations:** a press counts where the part has its place and not where it is drawn on its way. A browser moves both.
  The shadow and the sizes of a part have no keyframes.
- **Fields that are drawn:** a password shows a star for each byte. No input method on a canvas.
- **Controls:** no date or color field.
- **Numbers:** a `u64` or `i64` beyond 2⁵³ is rounded in an event of the page.
- **Requests:** at most 8 in one `update` and 256 on their way. Further ones are left out, and the
  console says so.
- **Tool:** making all targets of one module takes about 14 seconds, of which the page takes 3.

## 10. Library or compiler

All of this is a library and a tool. The compiler needed repairs and no new language feature.

- Classes, events and models are ordinary enums and structs, so the checker already finds a missing style, an unhandled
  event and an index out of range.
- `view` compiles for the page, the world and the tool that writes the HTML without a change.
- A constant table of styles is read at build time by the tool and at run time by the drawn targets.

The largest repair: `link --platform web` kept functions whose only call had been inlined. The program of the shelf fell from
92,348 to 30,110 bytes, and every other web program gets smaller too.

What the compiler could add later: generating the glue that the tool writes from templates today, resolving styles that
do not depend on the model at compile time, and accepting a font file as a constant.

## 11. Prior art

| Source | Taken | Left out, and why |
|---|---|---|
| [CSS specifications](https://www.w3.org/TR/css-2024/) | the layout algorithms and their names | margins, floats, order, specificity: they hide errors or change meaning by context |
| [Elm](https://guide.elm-lang.org/architecture/) | model, update, view; events as data | subscriptions: a timer that asks for itself again does that |
| [elm-ui](https://github.com/mdgriffith/elm-ui) | spacing belongs to the parent | its own layout vocabulary and the wrappers it needs in HTML |
| [Yoga](https://www.yogalayout.dev/) and React Native | one layout on native targets | flexbox alone; a different default from the web |
| [Taffy](https://github.com/DioxusLabs/taffy) | testing against layouts measured in Chrome | its code |
| [StyleX](https://stylexjs.com/) and React Strict DOM | styles as typed constants, no cascade between components | atomic class names: smaller at scale, but nobody can read the sheet |
| [Flutter](https://docs.flutter.dev/platform-integration/web/renderers) on the web | one drawn interface everywhere | a canvas as the only web target, with a second tree for screen readers |
| [Svelte](https://svelte.dev/), [Solid](https://www.solidjs.com/) | little code in the browser | compiling each assignment into DOM updates: it needs language features, and comparing a tree of this size costs microseconds |
| [Phoenix LiveView](https://hexdocs.pm/phoenix_live_view/) | complete HTML first, then small changes | the server in the loop |
| [Astro](https://docs.astro.build/en/concepts/islands/) | static pages with live components in them | |
| [Clay](https://github.com/nicbarker/clay), Dear ImGui | building the tree again each time, without allocation | drawing as the only output |
| [WAI-ARIA in HTML](https://www.w3.org/TR/html-aria/) | native elements before roles | |
