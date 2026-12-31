# The original as a reference

Whether this port plays Doom one to one is decided by the original. These files make a program of the simulation of the
[released source](https://github.com/id-Software/DOOM), commit `a77dfb96cb91780ca334d0d4cfd86957558007e0`,
`linuxdoom-1.10`, which plays a demo and writes a digest of the whole state after each tic. The port writes the same
lines ([traces.puck](../traces.puck)), so the first line that differs names the tic.

    sh src/temporary/pc/000/reference/build.sh <an empty folder>
    puckc run src/temporary/pc/000 --data wad=doom1.wad --text "words=-gameversion 1.10 -timedemo demo1 -states" --ticks 520 --export states=demo1.txt

The first line needs Emscripten and fetches the source and the data files, each checked by its digest. The second one
needs neither. `-gameversion 1.10` has the port play like the released source: without it the port plays the shareware
as 1.9 did, which is another game from tic 1266 of its first demo on. A tick of a timed demo plays 16 tics, so 520 ticks
are enough for each of the eleven, the longest of which has 7,117 tics.

With a tic behind it (`node reference.cjs doom1.wad DEMO1 1266`, `-states 1266`) both write each word that is folded,
with its name.

| File | Content |
|---|---|
| `reference.c` | what `d_main.c`, `d_net.c` and the `i_*.c` of the source have for the others, without window, sound, network and clock, and the loop over the tics |
| `digest.h` | the digest |
| `program.c` | what the `i_*.c` alone have, for the whole program with its title, menus and pictures. It takes keys from a script and writes a digest of each picture. `build.sh` does not build it. |
| `info_prototypes.h` | the parameters of the functions that `info.c` names |
| `own_strupr.h` | takes the `strupr` of the library out of the way of that in `w_wad.c` |
| `sources.sha256` | the digests of the 115 files of the source that go in |
| `states.sha256` | what the eleven demos are to come to |

## A line

    1266 d3fea692 73a1475b 6fe234b2 1cb9ba9e 8fdb5fd8

The tic, counted from 1, and five digests: of all words, of the random numbers and the time, of the players, of the
things, and of the level. Each is FNV-1a of 32 bits over words of 32 bits, the lowest byte first.

- **Random numbers and time:** `prndindex`, `rndindex`, `leveltime`.
- **Each player who plays:** the place of his thing, its position, momentum and angle, `playerstate`, health, both
  numbers of the armor, the weapon and the next one, what he owns of weapons, ammunition, powers and cards, the state
  and the tics of both sprites, the three counts, and `viewz`.
- **Each thing in the order of the thinkers:** type, position, momentum, angle, the number of its state, tics, health,
  flags, and the place of its target or -1. Behind all of them their number.
- **The level:** of each sector both heights and the light, of each line its special, of each side both offsets.

A place counts the things in the list of the thinkers from 0 on. Addresses are in no digest.

## What was changed

No file of the source is. What a compiler of today needs is in the options of `build.sh` and in three places beside it:

- `info.c` declares its functions without parameters. A linker for WebAssembly would put a trap in the place of each, so
  `info_prototypes.h` says the parameters. Nothing but the type of the declaration differs.
- `w_wad.c` has a function `strupr` that returns nothing, and the library of Emscripten declares one that returns text.
  `own_strupr.h` gives that of the library another name.
- The demos are of version 1.9 and the source calls itself 1.10, so it would refuse them. `reference.c` changes that byte
  in the lump. The form of a demo is the same in both.

The overruns of the source are as they were. Where one happens it writes over what lies there in this program, and not
over what lay there in the one of 1995.

A 32-bit build has the sizes of the time: `int`, `long`, pointers, `boolean` and enums have 32 bits, `char` has a sign,
and members lie at multiples of their size. The program for DOS was made by another compiler, which could give an enum
fewer bits. The files of the game hold no enum, and none is counted past its end. `FixedDiv` of the release divides
floating-point numbers, where that program divided whole ones. The eleven demos come to the same with both.

`states.sha256` was made without a C compiler: a translation of the same files to JavaScript, function by function, over
one memory with 32-bit pointers. Emscripten 6.0.3 on another machine then came to the same for all eleven, which proves
both. On that machine the lines of the port were compared with those of the C program as well, and all 49,893 are equal.

## License

As [the port](../README.md#origin-and-license): the GNU General Public License, version 2 or later.
