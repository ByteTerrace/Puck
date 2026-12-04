# The press: a typing game in the world

The press is a typesetter's bench in the debug world's gallery lobby. A player
walks up to it, sits, and sets type by typing. It is the debug world's place for
everything a keyboard is beyond movement keys: typed text as timed input, the
lamps under the keys, text that moves a glyph at a time, music that follows
play, and a kept picture of a best run. This page is its design. How to play it
and read it over the console is in [the place's prior-art page](../../experimental/debug-world/press.md).

## The fantasy

Puck's worlds are written. Everything a player sees in one was typed by an
author, so the game about typing is a game about setting words into the world,
not about shooting things with them. The bench has three channels. Slugs of
type, each carrying a word, come down the channels toward the composing stick
at the foot of the bed, one step on each beat of the world's score. Type a
slug's word and it is set: it drops back into the bed and the next one is cast.
Leave a slug alone and it reaches the stick unset and is lost. Three lost slugs
and the run is over, "out of sorts", which is what a printer who has run out of
a letter is.

The genre is typing action: words arrive, the keyboard is the only control, and
speed and accuracy are the score. The design is the press's own. Nothing is
attacked, the pressure is a rhythm rather than a chase, and a run is a page set
well rather than a wave survived.

## Rules of play

- A typed letter that begins a waiting word locks the player onto that slug,
  the furthest along if several begin with it. Each letter after it must be the
  word's next.
- A wrong letter is a miss. It ends the run of set words and the lock holds.
  There is no backspace: type is cast, not edited.
- A set word scores its length times ten, plus two a letter for each word of
  the run before it, up to ten words.
- Six set words turn the page. Page one runs one channel of three and four
  letter words at a step every two beats. Page two opens a second channel and
  the five and six letter case. Page three opens the third channel and the long
  case, and the slugs step on every beat.
- Standing up ends the run at once. The best score stays.

Every number above is a parameter of the standard package's typing play, and the
words are a list of strings in the place's document.

## How it teaches without a word of instruction

The bench is in the lobby, the first room a player crosses on the way to the
exhibits, between the map board and the desktop computer, with `PRESS` raised
on its front like any plaque.

1. Standing in reach, the keyboard goes dark but for one key, the context
   button's, in the bench's brass colour. A player with a lit keyboard is shown
   the one thing to do. A player without one has the binding bar, as at every
   table in the world.
2. Seated, the camera leans in over the bed, the first slug rises out of it and
   its word is on the slug's face. The word's first letter lights blue on the
   keyboard. The first press is the lesson: the letter on the slug fades into
   the brass and the next one lifts, the key flashes white, the next key lights,
   and the keys after it glow dimmer, so the hand is led one letter ahead of
   the eye.
3. A wrong key flashes every letter red and shakes the word on its slug.
4. Page one cannot be failed quickly: one short word at a time, ten seconds to
   set it. By the time two channels run, the lock on a word has been met a dozen
   times.
5. The music is the last teacher. The slugs step on its beat from the first
   one, and setting words in a row brings another voice in, so a player hears
   that they are doing well before reading the score.

## The capabilities it wires, and how each is used for real

The press's own source is prior art in `experimental/debug-world/press.puck`
(`press.puck` below); the standard's typing module and the fresh debug world's score
carry what has been rebuilt.

| Capability | What the press does with it | Authored in |
|---|---|---|
| Typed text as input | Every character is a Text event at the time it was typed, judged by one rule against the word's letters. A replay reproduces every keystroke. | `typingPlay` in `worlds/standard/typing.puck` |
| Keyboard lamps | The `keyLights` section lights the next letter, the two after it, each waiting word's first letter and the stand-up key, from state cells and the active binding page, and flashes on a hit, a miss and a lost slug. | `press.puck` |
| Text on a part | Each slug carries its lane's word as a text paint on its top face: lettering laid out from the lane's state cells each frame, lit as the brass is, riding the slug down the bed, with no bake when the word changes. The proof pinned by the case is another, set from the run's page, score, best and slugs left. | `press.puck` (`paints[].text`), drawn through `WorldSurfaceTexts` |
| Per-glyph text | A slug's word is marked up: a `caret` effect fades the typed letters into the brass and lifts the next, and the rule swaps it for `shake` for a moment after a miss. | `press.puck`, each glyph's channel from `TextGlyphChannel` |
| Seated framing | Sitting eases the seat's camera onto a view of the bed and standing eases it back: a `views.framings` row that reads the play's `typingSeat` cell and names a camera program the place authors. | `press.puck` (`views.framings`, `views.programs`) |
| Music direction | The score moves to the `press` segment when a run starts and `press-run` at the second page. Every voice joins on a bar line; a second and a third are layers held by cues the rules emit while the run of set words lasts, and a set word, a lost slug and a page turn are stingers. | `worlds/debug/score.music.json`, the rules' cues |
| Frame capture | A `highlights` row keeps the frame half a second after a new best score, through the capture sink. | `press.puck` |
| Speech | The run's last line, `OUT OF SORTS`, is spoken once by the HUD's text speech. | `press.puck` |
| State-driven motion | The slugs are parts of the bench's creation. Two drivers on each read the lane's state cells: one lifts it out of the bed, one carries it down the slope, eased so it settles into each notch. | `press.puck` |

The engine learned seven things to make this possible, each general: the
`keyLights` and `highlights` document sections with the loop that writes lamp
arrays, HUD text markup, a `caret` text effect, a `scalars` builtin that turns
an authored string into the numbers a Text event carries, text paints
(lettering on a creation's surface bound to state), and seat framings (a camera
program a seat eases to while a state cell says so). None of them knows the
press exists.

## What makes it Puck

- **It is a place.** The game is not a mode or a menu entry. It has a spot in
  the lobby, a spawn point, a region other rules and the benchmark route can
  read, and a body that stands in front of it.
- **It is documents.** The rules, the words, the bench, the lettering, the
  seated view, the lamps and the sound are `.puck` and three small JSON assets. The reusable half, a
  typing game with no place or look, is in the standard package for any world
  to import with its own bench and word list.
- **It runs where the world runs.** The judgement is simulation state, so it
  is the same on a remote authority as in one process, and a headless scenario
  plays a run by submitting text.
- **The keyboard is part of the world.** Lamps, slugs and sound are three
  readings of the same state cells, so they cannot disagree, and another seat's
  view of the bench shows the same words on the same slugs.

## What it does not do yet

- The bench reads as a typesetter's frame: a drawered cabinet, an iron bed
  with steel rails, an upper case of type and a proof pinned beside it. It is
  still built from boxes: its edges are hard, the case's type is one letter a
  compartment, and nothing on it is worn.
- A lost slug and a set one leave the bed the same way. The stick should fill
  with the set words.
- One seat plays, and the seated view follows the play's one `typingSeat` cell,
  so a second local seat would be framed with the first. The standard's play
  takes a seat number; a second bench or a shared one needs the lanes and the
  seat cell keyed by body, which the framing's `when` and the lamps' rows
  already read (`$body`).
- A shaken word smears for the third of a second it shakes: the view's
  temporal reconstruction averages the moving glyphs.
