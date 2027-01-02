# Reference

`build.sh <checkout> <folder>` compiles the files of [n64-rs-decomp](https://github.com/fzurita/n64-rs-decomp) (at
`266cfb8`) that the port has so far, as they are, together with `reference.c`
(and the headers beside it, one for each part), into the program `reference`. It needs
no data of the game: where the originals read tables of the cartridge, `reference.c` has values of its own, and the
ground is that of [Landscapes](../landscapes.puck).

    sh build.sh ../../../../../../n64-rs-decomp /tmp/reference
    /tmp/reference/reference 400 > reference.txt
    puckc run $(world trial) --ticks 12004 --fresh --text "words=400" --export lines=port.txt
    tr -d '\0' < port.txt | diff - reference.txt

Both ask the same questions, drawn from one word, and write a digest of the answers to each block of them. Where a line
differs, `reference <group> <first> <count>` and `words=<group> <first> <count>` give a digest of each question, and
`reference <group> <case>` and `words=<group> <case>` each word of one.

`world` is the function of the [port's page](../README.md) that names the modules of one world.

`CC` and `FLAGS` name another compiler. With `gcc -O2`, `gcc -O0` and `clang -O2` the lines are the same, so nothing in
them hangs on what a compiler makes of the C.

A run takes as many ticks as there are blocks in all 30 groups, and 4 more.

What differs from the console:

- It turns results below the least normal number into 0, and has its own rule for a number too large for a whole one.
  Here both sides do as x86-64 does. 47 flights were flown with such results made into 0: they differ in numbers below
  1e-30 alone, and nobody flies another way. What the console does with a number too large hasn't been tried.
- The constants of `sinf.c` and `cosf.c` are written as two words with the high one first. `build.sh` swaps them.
- The questions about sights have stand-ins for `tile_cache.c`, water and light, which hand out one tile after another.
  Those about light use `tile_cache.c` itself, and leave out water and pictures.
- Matrix products, the places of a curve and the first test of the ball around a model are machine code in the original.
  Here they are the C that the authors of the decompilation wrote for it (`pc_hle_rs_asm.c`), so what they agree with is
  as good as that.
- The light on corners is machine code too, with the same remark. Its store of light stands at the address that it has on
  the console, as the C expects it there.
- The tables for how a material mixes and how it is written are the cartridge's. Here each holds its own index, so the
  questions show that both sides pick the same way, not what the way does.
- `mbi.h` makes a matrix of `long` numbers, which have 64 bits here. `build.sh` gives it numbers of 32 bits.
- The originals keep addresses in 32 bits, so what they work with is put in low memory.
- Not asked: textures that are films (`TexAnim_Tick`), sprays that begin other sprays, the flags of a scene that keep
  work from one frame to the next, and flat pictures over the screen.

## What the original does in a real level

`tracing.c` and `tracing_moves.c` go into the decompilation's own PC build (`pc_port`), with `-Wl,--wrap=Craft_Fly` and
`-Wl,--wrap=AiMove_Update` and the sine of the game itself. With `RS_TRACE=<folder>` it then writes `ground.bin`,
`flight.bin` and `moves.bin`: what goes into each step of the player's craft and of everyone who moves by itself, and
what comes out. `RS_AUDIT_LEVEL`, `RS_AUDIT_CRAFT` and `RS_PAD_SCRIPT` say what is flown. It needs a dump of the
cartridge, and the recordings hold parts of it, so neither belongs in this repository.

    puckc run $(world replay) --ticks 4000 --fresh \
      --data ground=ground.bin --data flight=flight.bin --data moves=moves.bin --export lines=lines.txt

flies each step again from the original's state and names every step that ends otherwise. `RS_CHASE=1` has whoever would
follow a path go after the player, which few levels do by themselves.

Such recordings found what made-up questions had missed: from the first time that something asks for a model until it is
drawn, the original keeps the ball around it, so whoever moves in between is met at its old place (`Hulls.keep_ball`).

What the original leaves open, and the port settles: who chases and looks for no things has whatever stood in memory as
the thing in its way, and here nothing; and a path that is over ten times within one step takes an event from behind its
list, and here none.

## What the original reads and sees

`tracing.patch` and the headers `tracing_*.h` go into the same build, the headers beside its own in `pc_port/include`.
With `RS_STOCK=<file>` it then writes a line with a digest for each file of models, for the ground, the lamps and the
water that it has read. With `RS_VIEWS=<file>` it writes for each fifth picture where its camera stands, which tiles of
the ground it draws, how fine, how high, how bright and with which picture, and which models it draws, where and how
detailed.

    puckc run $(world stock) --ticks 880 --fresh \
      --data rom=rogue.z64 --text "words=levels" --export lines=lines.txt
    puckc run $(world vistas) --ticks 700 --fresh \
      --data rom=rogue.z64 --text "words=0" --data views=views.bin --export lines=lines.txt

The first writes the same lines as the original, but in another order (`files` and `models` in place of `levels` give
the other two kinds). The second names every picture in which the port sees something else, and counts what agrees.

The recording doesn't say which lamps move, so tiles in their light are left out where light is compared. It has no
clock where a level has no water, so there it isn't known which of several pictures that take turns is due. Any of them
counts, and the last line says how many are not the one that the port would show.

## What the original is asked to play

With `RS_SOUND=<file>` the same build writes down what the game asks of its sound: groups, songs, effects, faders, what
sounds in space, what is said, and which place of a level asks for another song. What its mixer is told by that stands
there too, and where each block of 192 samples is put together. `IJIM_MUSYX_DUMP_RAW=<file>` has what comes out, and
`RS_SPEECH=<file>` what the voices got that say something. `RS_PLACES=<number>` sends the choice of songs to the
level's own places in an order that this number gives, with some of their values changed, and `RS_EVERY=<number>` makes
that rarer.

    puckc run $(world soundings) \
      --ticks 700 --fresh --data rom=rogue.z64 --data asked=sound.bin --data said=speech.bin --data heard=out.raw \
      --export lines=lines.txt

asks the port for the same in the same order. It has a second mixer, which does what the original's was told. Both have
to be the same before each block, and the block has to be the one that came out. The last line counts them.

The recording has one thing at a time: what is said, the tick that unpacks it and the mixer wait for each other, which
they don't in the original.

Where the original takes a value from a table without looking how long that is, the port does as the memory there
would have it (`Instruments`, keys far above the one that was recorded). In one case it doesn't: when more places are
left than were entered, the original reads what lies before its list of songs. The game's own places can't do that.

## What happens in a level that is flown

`tracing_things.c`, and `tracing_menus.c` and `tracing_dials.inc` beside it, go into that build too, with the game's own sine (`tracing.patch` names it `game_sinf.c` and
`game_cosf.c`; they are the files that `build.sh` makes of `sinf.c` and `cosf.c`). With `RS_THINGS=<file>` it writes for
each tick what the player holds and the word of the dice, and after each part of the tick who is there, where, how
harmed and in which state, the numbers that each keeps to itself, the camera, each sound that was asked for, what the
mission knows, each spark and each mark on the ground, and where each moving part of a model is.

    puckc run $(world sorties) \
      --ticks 1500 --fresh --data rom=rogue.z64 --data things=things.bin --text "words=sounds" --export lines=lines.txt

flies the level again from its beginning. Nothing is handed over but the buttons, so one wrong number spoils all that
comes after it. The last line counts the words that were compared and those that were wrong. Without `sounds` it leaves
out what is heard.

A level that is left alone shows little. So more words change what happens in it, on both sides alike:

| Variable | What it does |
|---|---|
| `RS_KEEP=<kinds>` | leaves out who isn't of these kinds |
| `RS_PLAIN=1` | leaves out the mission |
| `RS_STORY="<number> f 3 4 c 1 2"` | changes these marks (`f`) and counters (`c`) of the mission at random, so that much of it comes about |
| `RS_FILMS=1`, `RS_ENDS=1` | lets the films within the level play, and lets the level end. Otherwise both are held back. |
| `RS_DIALS=1`, `RS_CAPTIONS=1`, `RS_PAUSE=<number>` | writes down the instruments as well, turns the written words of the radio on, and has the player open the menu of the level at random and press what is in it |
| `RS_ARMS=real`, `RS_BETTER=<marks>` | gives the craft its second weapon as the game does, and better ones |
| `RS_ALL=1`, `RS_WAITS=1` | Everybody is there at once, whatever the mission says. Now and then somebody has to wait. |
| `RS_AUDIT_4MB=1`, `RS_LOW=1`, `RS_ROOMY=1` | The console has no memory pak. It has one, but the picture has half the lines. It never runs out of memory, which it does in a few levels without the pak once everybody in them is awake. The first two hold for films and menus too, and the recording says so. |
| `RS_PLACE=<kind>,<n>` | The craft begins beside the <n>th thing of that kind. |
| `RS_STRIKE=<ticks>`, `RS_PREFER=<kinds>`, `RS_AIM=<number>` | Somebody is hit from nowhere every so many ticks, most often one of these kinds. The number begins the dice for that, and says from which side one begins. |
| `RS_TRIP=1`, `RS_TOW=<n>`, `RS_FAILS=1` | trips walkers, ties them up with a cable, lets a shield fail |
| `RS_DEADLY=1`, `RS_FRAIL=1`, `RS_UNHARMED=1` | Each hit is a heavy one. Everybody breaks at the first hit. The player can't be harmed. |

Three worlds read such a recording: `sorties` for a flight, `screenings` for a film and `rehearsals` for the menus.

    puckc run $(world screenings) --ticks 900 --fresh --data rom=rogue.z64 --data things=things.bin --text "words=sounds" --export lines=lines.txt
    puckc run $(world rehearsals) --ticks 900 --fresh --data rom=rogue.z64 --data things=things.bin --export lines=lines.txt

`RS_FILM=<level>,<before, after or another>,<craft>,<medal>,<gifts>` has the original show one film.
`RS_MENU=<screen>,<told>,<level>,<craft>,<highest>,<marks>,<codes>,<status>,<number>` has it begin with one screen of
the menus, where somebody presses keys at random. `RS_KEYS` names keys to press first. Every sheet, letter, model and
lamp of each picture is compared, and so are the sounds and what is written into the book. `RS_DEMO=<number>` has it
show one of the flights of the title, which `sorties` flies again with the word `demo` from the cartridge's own record
of it.

A few lines of the PC build read a table of the cartridge the wrong way round, where the console reads it right: the
pattern of the lamps in a cockpit, the goals of a mission, some events of the films, the places of the crafts beside a
level, the speech of the hangar, the colours of a shield that is hit, three tables of its effects, and which kind of
lamp each lamp of a table is. `tracing.patch` mends them, and the port does as the console does.

What hangs on memory that the original never sets, so that only a console could tell: how the plates of the reactor
stand in the film before the level on Sullust, and whether the last line of a text in the command center glows once more
before it goes. The port has the plates stand still, and has nothing in the memory behind a text. When all 192 places
for things are taken and a large one is needed, the original gives up one that stands far away, and the port doesn't.
The most that any mission had at once were 153.

The course of the whole game (`Campaigns`) is held against `game_loop.c` itself, with stand-ins for the menus, films and
flights that answer at random (`looping.c`, which `build.sh` makes into `looping`). `levels` is the game's table of
levels, 32 rows of 4 bytes of which the last says the usual craft.

    /tmp/reference/looping 60000 1 run levels
    puckc run $(world itineraries) --ticks 62 --fresh --data rom=rogue.z64 --data run=run --export says=says.txt --export wrong=wrong

compares what comes next and what the game knows by then, in 60,000 parts of the game.

## What it looks like

With `RS_PICTURES=<path>:<tick>,<tick>` the PC build keeps what its renderer, RT64, draws in these ticks, and with
`RS_STEADY=1` the clock stands still for that, so that a picture shows the same moment each time. Tick `n` of a level is
what `games` shows with `at(<2n - 1>, capture)`. Beside each other, and with the lines that a console's screen leaves
out cut off, most moments of the levels, films and menus differ by 1 to 6 of 255 on average. Most of that is where a
texture is mixed in another way, and where an edge falls on another pixel.

This comparison isn't finished. In fog, a see-through surface takes how clear it is from its first corner alone in the
original, and from each corner here, which shows on the beam of the power generator. The film before level 15
after 14 seconds and the one after level 7 after seven differ by 10, which hasn't been looked into yet. Flights with
large blasts, walkers and shields haven't been held beside each other.

Three differences stay. RT64 doesn't cut what lies farther away than the picture goes, though the game's own graphics
program has the plane for it, so the port does. A pass of Puck adds light as the eye would have it and the console as
its numbers are, which makes smoke and shields paler or whiter. And in the film of the makers one tile of the ground
close to the camera has its texture shifted. Both ask for the same one there, so that is probably RT64's.
