# Doom

Doom (1993) as a world of this engine: the same simulation tic for tic, the same picture point for point, its sounds,
and its music by the sound chip of the time. The game's data is not here. You need its data file, such as `doom1.wad`
of the shareware, `doom.wad`, `doom2.wad` or those of [Freedoom](https://freedoom.github.io).

## Playing

    puckc run src/temporary/pc/000 --data wad=doom1.wad
    puckc page src/temporary/pc/000 --serve

`puckc check --program doom` checks it with the library, without the data file. The second command above gives a page at `http://127.0.0.1:8080/?play=doom` that asks for the data file and keeps it in the
browser. Click into the picture for the mouse, and press Escape to have it back.

The arrows walk and turn, W, A, S and D walk too, Ctrl shoots, the space bar or E opens, Shift runs, Alt and the arrows
step aside, `,` and `.` do that too, 1 to 7 choose a weapon, Tab shows the map, and Escape the menu. The mouse turns and
shoots, and a gamepad works too. Saved games and what the menu chooses stay in the run directory, or in the browser.

`--text "words=..."` gives the words of the command line of the time, and in a page `&words=...`:

| Words | Meaning |
|---|---|
| `-warp 1 3` `-warp 7` `-skill 4` `-episode 2` | begins there |
| `-nomonsters` `-fast` `-respawn` `-turbo 200` | as they say |
| `-playdemo demo1` | plays a demo, and leaves |
| `-timedemo demo1` | plays it as fast as it goes, with all its frames, and shows how many tics it had and what they came to |
| `-states` | with `-timedemo`, writes a digest of each tic, which `--export states=file` takes out ([reference](reference/README.md)) |
| `-record x` `-maxdemo 128` | records one until Q or until it has so many KiB, and leaves. `--export demo=x.lmp` takes it out, and `--data pwad=x.lmp` with `-playdemo demo` plays it. |
| `-gameversion 1.9` | plays like that program: `1.666`, `1.7`, `1.8`, `1.9`, `ultimate`, `final`, `final2` or `1.10`, the released source. Without it, like the one that the game came with. |
| `-classic` | only the keys of the time: without W, A, S, D and E |
| `-loadgame 0` | begins with a saved game |
| `-nosound` `-nosfx` `-nomusic` `-opl3` | silence, or music on a chip with 18 voices |
| `-net 1 10.0.0.2` `-port 5029` `-deathmatch` `-altdeath` | a game with others, with `--network` |
| `-timer 10` `-avg` | in a deathmatch, each level ends after so many minutes, or after 20 |

`--data pwad=more.wad` gives a file that changes the game, and `--data config=default.cfg` the settings that the setup of
the time wrote: keys, by their scan codes, buttons of the mouse, what Alt and a digit say to others, and what the menu
has. What the menu has counts once for each file, and what is chosen there later stays. With such a file only its keys
steer, as with `-classic`. When the game ends, its page of text stands in the terminal, but a web page does not show it.

For a game of several, each names its own number and where all others are, in the order of their numbers. The first one
says what is played. On two machines:

    puckc run src/temporary/pc/000 --data wad=doom1.wad --network --text "words=-net 1 10.0.0.2 -warp 1 1"
    puckc run src/temporary/pc/000 --data wad=doom1.wad --network --text "words=-net 2 10.0.0.1"

A machine can also be `10.0.0.2:5030`, or have a name: `--find mate.local --text "words=-net 1 mate.local"`. A page
plays along with `?play=doom&network&words=-net 2 10.0.0.1`, if its server runs with `--network` and its machine is
reached at the port.

## What it comes to

| Demo of `doom1.wad` (1.9) | Tics | Game at the end | All frames |
|---|---|---|---|
| `DEMO1` | 5026 | `5de515ab42528623` | `a4359f3a78649cb3` |
| `DEMO2` | 3836 | `d5c26c8c10a9601c` | `976be53006066f2b` |
| `DEMO3` | 2134 | `f2503bcb3af99d9c` | `4c6d0e2340a1d67a` |

`-timedemo` shows these on every system.

The [released source](reference/README.md) decides whether that is Doom. It and the port write a digest of the whole game
after each tic: random numbers, players, things, sectors, lines and sides. With `-gameversion 1.10` these are equal at
every one of the 49,893 tics of eleven demos, the three above and the eight of Freedoom 0.13.0. So are all pictures that
the whole program shows of them, with wipes, bar and messages: each of the 64,000 points, and the colors.

The port has the other versions differ from it in the distance at which sounds fade, the precision of floors, the sky of
the second game, a skull that hits the floor, what ends an episode, and the teleports of Final Doom. These follow
Chocolate Doom, and no program of 1995 was run to confirm them. As 1.9 the port was held against Chocolate Doom's
program, and every picture of these is the same in both:

- the eleven demos, the title with what follows it, menus, help, cheats, a saved game, the map, and low detail
- 190 public recordings of the shareware by up to three players, of which five go through all nine levels in one go.
  Those of one player reach their exits, but for one that does so in no program. Those of several that begin on `E1M1`
  reach none in any program either, so their level may have been another one.
- `E1M1` from its start to its exit by keys and a mouse, played and recorded in a window and in Chrome
- rooms with up to 180 lines across a shot, and 17 special ones under a step, which made the programs of the time write
  over other numbers

The music writes the same into its chip as the player of Chocolate Doom, for the 13 pieces of the shareware and the 41
of Freedoom. All 108 effects are mixed as in the released source, but for the first and last 16 samples of each, which
the program of the time left out.

Chrome comes to the digest of each tic for all eleven demos. Of the three above, Edge does for the first and the third,
and Firefox for the second and the third.

Where the program differs from the released source on purpose:

- The source reads past the end of a picture in some columns, and shows what lies there in memory. Here that is 0. The
  pictures above were compared with a reference that has 0 there too, and without it 1 in 200 has a few other points.
- In the released source low detail draws half of the view, and its list of farewells lacks two commas. Both are here as
  in Chocolate Doom.
- More than 128 floors and ceilings in a picture end the source with an error. Here they are drawn.

## Origin and license

The files here are ported from these sources and are under the [GNU General Public License](LICENSE), version 2 or, at
your option, any later one:

- [the Doom source](https://github.com/id-Software/DOOM) of id Software, Inc., `linuxdoom-1.10`, Copyright (C) 1993-1996
- [Chocolate Doom](https://github.com/chocolate-doom/chocolate-doom) 3.1.0 of Simon Howard and others, Copyright (C)
  2005-2014: what the released source lacks or has differently from the program of 1995 (below), the player of the music
  and the mixing
- the Nuked OPL3 emulator 1.8 of Alexey Khokholov, Copyright (C) 2013-2018, which is part of that

`plates.puck` and `doom.puck` are new, and under the same license. Nothing outside of this folder has code of these
sources. The story and the messages in [sayings.puck](sayings.puck) are those of the source. No picture, sound, music
or level is here.

## What differs from the released source

The release is of a later state than the program whose demos are above, and Linux needed other things. Taken from
Chocolate Doom, which restored them, are:

- a skull that hits the floor turns around only in the Ultimate and Final Doom, and which death ends a level goes by the
  game too
- a shot goes on through a line without a back side, and a missile whose shooter is gone names nobody
- more than eight crossed lines in one step write over what lies behind them, as far as games depend on that, and a
  donut without a neighbour takes the height that lay in its place in memory
- more than 128 things and lines that one trace crosses do so too
- a table of rejected sights that is too short is filled up as the memory of the time was
- floors and ceilings are drawn with ten bits for the whole and six for the part of a place, as the program of the time did

What an address was in such a place is a guess, for it differs from start to start. The limits on planes, walls and
sprites in a view are higher, so that no level ends the game.

Not here are joysticks of the time (a gamepad has buttons of its own), serial lines and modems, the number of voices in
`default.cfg`, a demo of more than 128 KiB, a net game with fewer commands than tics (`-dup`, `-extratic`), the lines of
text at the start, the sign of a disk while something is read, and what helped those who made the game: `-devparm` with
its screenshots, `-debugfile`, `-wart`, `-regdev` and the like. The shareware takes a `pwad`, which the source refused.
