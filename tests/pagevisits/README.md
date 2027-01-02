# Visits to a page

[`visits.mjs`](visits.mjs) opens a page of `puckc page` as a player does and looks at what the [page](../../spec/web.md)
asks, plays and keeps, that it has its style sheet, and that a link opens the world that it names. It drives a Chrome that nobody sees, with an empty profile that is gone at the end, and needs
Node and Chrome. The visit creates the profile beside the page folder under `out`.

```
puckc page tests/pagevisits/caller tests/pagevisits/reader --out out/visits
node tests/pagevisits/visits.mjs <path of puckc> out/visits
```

An optional third argument names Chrome. Arguments after it, such as `--cores 4 --cache-at out/i1-cache`,
go to `puckc`. A lost browser connection, a command without a reply or a failed comparison ends the visit with 1. The worlds
[`caller`](caller/caller.puck) and [`reader`](reader/reader.puck) are there for these visits alone. One visit has the
browser give up a step that writes a save. Others give the same file to the page and to `puckc run`, and compare what both
note of it. The editor visit adds an example and runs it in the browser. It also checks an edit made just before
switching files and an edit that empties a file.

[`editor.mjs`](editor.mjs) tries the [editor](../../src/editor/README.md) of that page. [`writes.js`](writes.js) has 92
steps, from typing to a rename, which run in the page. The visit adds real keys and an input method, checks that the
colors lie under the letters at the size of a desk and of a phone, and prints how long a letter, a new line and a scroll
take in a text of 8,785 lines. It ends with 1 if a step fails.

```
node tests/pagevisits/editor.mjs <path of puckc> out/visits
```

A browser that no program can drive, such as Safari or that of a phone, can run the same steps from its console, as the
first lines of `editor.mjs` say.

To compare a generated canvas with its native picture, pass the output folder of [interfaces](../../tools/interfaces/README.md)
and the base name of the picture. This visit requires a nonempty, nonuniform picture and compares every pixel.

```
node tests/pagevisits/visits.mjs <path of puckc> out/shelf <path of Chrome> --picture shelf
```

The [large tree](many.puck) reserves 16,384 parts and 1 MiB of text and draws 600 paragraphs. To exercise
the page writer, native painter and canvas with that tree, run

```
<path of interfaces> tests/pagevisits/many.puck --puckc <path of puckc> --out out/many --letters worlds/gloves/JetBrainsMono-Regular.ttf
node tests/pagevisits/visits.mjs <path of puckc> out/many <path of Chrome> --picture many
```

[`builds.mjs`](builds.mjs) has the compiler of a page build that page, itself in it, and holds every file that it made
against the file of the page, byte for byte, but for the folder `work`, in which `puckc` builds. The page is one that
`puckc page --compiler-sources` made of the checkout, without further folders of worlds. It ends with 1 and names what differs, what was not
made and what only the page made, and it has failed if `puckc.wasm` was not compared. Under node it also has that compiler
link programs that take more stack than a page has itself, since the system that a program is for sets how much it may take.
With one word the compiler runs
under node, with each folder listed in reverse, since a page must not hang on the order in which a disk lists files. With
`puckc` first the command `page` is typed into the page in headless Chrome. Either takes some
minutes and about 4 GiB.

```
puckc page --compiler-sources --out out/page
node tests/pagevisits/builds.mjs out/page
node tests/pagevisits/builds.mjs <path of puckc> out/page [<path of Chrome>]
```

[`visits.mjs`](visits.mjs), `editor.mjs`, `builds.mjs`, `own.mjs` and `doom.mjs` drive Chrome by [`chrome.mjs`](chrome.mjs).

[`holds.mjs`](holds.mjs) holds what a page folder has of the compiler's sources. It has `puckc` make a page with
`--compiler-sources` in the folder, which has to write `tree` for that page, and then one without it in the same folder,
which has to leave none. It says nothing of its own if all holds and ends with 1 otherwise. Arguments after the folder
go to `puckc`.

```
node tests/pagevisits/holds.mjs <path of puckc> out/holds
```

[`inputs.mjs`](inputs.mjs) takes the listeners out of the [page](../../src/host/web/page.js) and plays events to them
that a browser sends: a gamepad that leaves while its motors run, and a composition whose last input is told twice. It
needs neither a page that is made nor a browser, says nothing if all holds, and throws what does not.

```
node tests/pagevisits/inputs.mjs
```

[`plays.mjs`](plays.mjs) plays each world of a page for a second under node with the page's own
[`system.js`](../../src/host/web/system.js), and needs no browser. A page that would not start, or a world whose tick
WebAssembly refuses, fails here. It ends with 1 then and shows what the page would have said.

```
puckc page --out out/page
node tests/pagevisits/plays.mjs out/page
```

[`stores.mjs`](stores.mjs) has the compiler of a page build a world over a store with saves, with its install record
and without it, under node. Without the record nothing is built over the saves. It says nothing if all holds.

```
puckc page --out out/page
node tests/pagevisits/stores.mjs out/page
```

[`keeps.mjs`](keeps.mjs) has the compiler of a page build a world twice and once more behind an edit, under node, each
time with the cache that the first build left. The second build has to take the plan from there, and the third has to prove
no line with `=>` anew. It says nothing if all holds. A second word names another world than `pinball`.

```
puckc page --out out/page
node tests/pagevisits/keeps.mjs out/page
```

[`faults.mjs`](faults.mjs) has the compiler of a page check tests that go wrong only as code, after more steps than the
interpreter takes: one that does not hold, one that faults and one that does not end. Each has to be told as that of its
block. It says nothing if all holds.

```
puckc page --out out/page
node tests/pagevisits/faults.mjs out/page
```

[`edits.mjs`](edits.mjs) edits a source, which stays as long as it was, while `puckc format` of a page is between
reading and writing it, under node. The edit has to stay. It says nothing if all holds.

```
puckc page --out out/page
node tests/pagevisits/edits.mjs out/page
```

[`exports.mjs`](exports.mjs) exports a world from the [website](../../src/site/README.md) for Windows, Linux and UEFI as
its workshop does, under node: the compiler of the site packages it, and the checks of the workshop read what came. Each
check has to refuse a build that lacks or changes what it looks at. The files have to be those that `puckc package`
makes, but for the entries of the worlds, whose seed is chance. It starts no game. The third word names another world than
`pinball`, and the fourth a folder that gets the ZIPs. The `puckc` has to be of the same sources as the site.

```
out/sitemaker --out out/site
node tests/pagevisits/exports.mjs out/site <path of puckc> [<world> [<folder>]]
```

Node 24 needs `--experimental-wasm-jspi` in front of the path. Node 26 has no such option and needs none.

[`own.mjs`](own.mjs) changes the [workshop](../../src/site/README.md#a-workshop-that-edits-itself) of that website in the workshop
and has the page build it. The edited editor has to open at the same line, build the next one, lead back from one that stops
at once, also after a reload, and end when no edit is left. With `compiler` at the end it edits the compiler in place of the
editor: that one has to build the same workshop and then the next compiler, which takes about ten minutes.

```
node tests/pagevisits/own.mjs <path of puckc> out/site <path of Chrome> [compiler]
```

[`doom.mjs`](doom.mjs) plays [Doom](../../worlds/doom/README.md) in a page and has the page's compiler rebuild it
while it plays. It needs a data file of the game, which is not in the repository, such as `freedoom1.wad` of
[Freedoom](https://freedoom.github.io). Without one it says that it was not run and ends with 2.

```
puckc page --out out/doompage
node tests/pagevisits/doom.mjs <path of puckc> out/doompage <data file> [<path of Chrome>]
```

It holds that:

- the address `?play=doom` opens Doom
- the page comes to the state of `puckc run` at each tic of the data file's first demo, read from the save that the
  browser keeps, and shows the same report at its end, with the digest of all pictures
- the picture is neither blank nor uniform while the demo plays and while a player walks through a level
- two edits of `doom.puck` in the page's editor tint the running game, which goes on from where the player stood and takes
  keys, without a reload
- the console of the page has no error

It says how long a tick, a frame and each rebuild took, and what memory the page has at its end. It leaves its pictures
and the states of both runs in `doom-pictures` beside the folder of the page. With `--wide` behind the other words, but
before the options of `puckc`, Chrome also has the wide arithmetic of 128 bits, and runs the other form of the code. What
it and `puckc run` keep, the data file among it, is in the folder for passing files and is gone at the end.

[`github.mjs`](github.mjs) needs no Chrome. It has the worker of the [workshop](../../src/site/README.md#worlds-on-github)
that works with GitHub do so in Node 24, against the [stand-in](../nettrials/README.md): a world goes up, both sides change
it and it comes back, and the key goes nowhere else. In another terminal `out/nettrials serve out/trial 18502` keeps the
stand-in open.

```
node --experimental-wasm-jspi tests/pagevisits/github.mjs out/site http://127.0.0.1:18507
```
