# The sixth run of 0.0.1 on the Steam Machine

`vnext-0.0.1` at 41bfb35ae9, the first run here from the seed that was rebuilt for it. Every command that takes a cache
had an empty one of its own, and one ran at a time. The seed makes itself: generations 1, 2 and 3 of `seed --make` ended
with 0, and 2 and 3 are the seed byte for byte, for Linux and for Windows.
[The commands](run6/commands.txt) and [what each check ended with](run6/checks.txt) stand beside this page. In the
commands `out/sixth1` is the folder of the run, and `edittrials` wants a copy of `src` in `out/sixth1/edits` first.

One command ended with 1. `page-builds` now builds the page, in 161 s and 2,295 MiB, under its limit of 2,560 MiB (the
fifth run ended out of memory). `puckc.wasm` is the native one byte for byte. `sources` is not, and so neither are
`tree` and `version`, which follow from it. Both pages hold the same 763 files in `sources`, in another order: the
objects of the node go in as the system lists them (`src/compiler/whole/webpages.puck:121`), which on this disk is in no
order, and nothing sorts them.

`mutate` holds now: all 8 mutants are detected, where 2 were not judged before. `states` has 34 worlds, one more.
`nettrials` ran four times, once of them with `loud`, and 573 held each time (565 before).
No visit in Chrome was made, since there is none on this machine.

[The plans](run6/plans.txt) has the plan digest and the seven stack figures of 35 worlds. The digests are the same from
`compose` for Linux, Windows and the web. `humblegamingdeck` stands in the place of `deck`. Of the other 34 only `gloves`
has another plan, from the compiler and not from its sources: its rules are the same, and its CPU memory fell from
984,453 to 478,917 bytes.

## Time and memory

Each ran once, on the 6 cores, so these are no measurements. Memory is the peak that the system counts for the command.

| Command | Fifth run (209d836514) | This run |
|---|---|---|
| `seed --make`, generation 2 | 45.3 s, 1.3 GB | 46.0 s, 1.3 GB |
| `check --program puckc --platform web --passes` | 121.0 s, 5.2 GB | 122.1 s, 5.3 GB |
| `check src/std --platform web --passes --isa both` | 106.7 s, 3.5 GB | 110.2 s, 3.7 GB |
| `check --each cases` | 177.2 s, 1.5 GB | 184.4 s, 1.5 GB |
| `states` | 179.0 s, 1.9 GB | 192.1 s, 2.5 GB |
