# Visits to a page

[`visits.mjs`](visits.mjs) opens a page of `puckc page` as a player does and looks at what the [page](../../spec/web.md)
asks, plays and keeps. It drives a Chrome that nobody sees, with an empty profile that is gone at the end, and needs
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
made and what only the page made, and it has failed if `puckc.wasm` was not compared. With one word the compiler runs
under node, and with `puckc` first the command `page` is typed into the page in headless Chrome. Either takes some
minutes and about 4 GiB.

```
puckc page --compiler-sources --out out/page
node tests/pagevisits/builds.mjs out/page
node tests/pagevisits/builds.mjs <path of puckc> out/page [<path of Chrome>]
```

[`holds.mjs`](holds.mjs) holds what a page folder has of the compiler's sources. It has `puckc` make a page with
`--compiler-sources` in the folder, which has to write `tree` for that page, and then one without it in the same folder,
which has to leave none. It says nothing of its own if all holds and ends with 1 otherwise. Arguments after the folder
go to `puckc`.

```
node tests/pagevisits/holds.mjs <path of puckc> out/holds
```

[`visits.mjs`](visits.mjs) and `builds.mjs` drive Chrome by [`chrome.mjs`](chrome.mjs).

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

Node 24 needs `--experimental-wasm-jspi` in front of the path. Node 26 has no such option and needs none.
