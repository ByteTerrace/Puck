# Measuring puckc

Scripts that time and count what `puckc` does and what it makes. Nothing in a build
or a test runs them. Call them from the checkout. They need `bash`, `node`, PowerShell
or .NET, as their endings say, and write into `out/measuring` alone.

| Script | Question |
|---|---|
| [times.sh](times.sh) | How long do a first link, a repeated link, a first check and a repeated check take, by each compiler? |
| [cases.sh](cases.sh) | How long does `check --each cases` take, by the number of workers, with results kept and with none? |
| [lengths.js](lengths.js) | From how many elements on is a function faster than before, and what does it lose below that? |
| [kept.sh](kept.sh) | Does a kept result notice an edit of what it follows from? |
| [crash.ps1](crash.ps1) | What does a run say of a worker that is ended from outside? |
| [json](json/speed.puck) | How many megabytes of JSON are read, checked and written in a second, by document and by way? |
| [ends.js](listing/ends.js) | How many equal ends of blocks and jumps to an end does the code of a program have? |
| [hot.js](listing/hot.js) | Which functions, and which instructions in one, take the time of a run? |
| [whole.sh](whole.sh) | Does a change of the compiler move whole programs: a build of `src/std`, `nightshift`, `cells`? |
| [lens.puck](lens.puck) | What do a copy, a clear and a hash take when their lengths come again, in a program without counts? |
| [machines.puck](machines.puck) | Does a jump through a table pay for a chain and for a `match`, drawn and learned? |

[json/small.puck](json/small.puck) has documents of 44 and 205 bytes that `puckc measure` and `puckc ask` take, and a
reader for the first one that is written by hand. For the large ones link [json/speed.puck](json/speed.puck) with the
folder that holds `twitter.json`, `canada.json` and `citm_catalog.json` of
[nativejson-benchmark](https://github.com/miloyip/nativejson-benchmark):

```sh
puckc measure Small design/measuring/json/small.puck src/std
stubs=$(ls src/stub/{gates,faults,cas,installs,terminal}.puck src/stub/test-root/root.puck)
puckc link design/measuring/json src/puckc/shell.puck src/std $stubs src/stub/linux --platform linux --out out/measuring/speed
out/measuring/speed out/measuring/documents
```

The last two scripts read a listing, which [Program.cs](listing/Program.cs) makes of a Windows program:

```sh
dotnet build design/measuring/listing/listing.csproj -c Release --artifacts-path out/measuring/listing
out/measuring/listing/bin/listing/release/listing.exe bootstrap/seed/puckc.exe out/measuring/seed.json
node design/measuring/listing/ends.js out/measuring/seed.json
pwsh design/measuring/listing/sample.ps1 bootstrap/seed/puckc.exe "check src/std --kept-at out/measuring/none" -Out out/measuring/std.hits
node design/measuring/listing/hot.js out/measuring/seed.json out/measuring/std.hits
```

The compiler of another commit is `git show <commit>:bootstrap/seed/puckc.exe > old.exe`.

## What misleads

- **Where the code lies.** Two compilers can differ by 2 % in a check only because the loop of the
  [interpreter](../../src/compiler/interpreter.puck) begins at another place of its cache line. Before calling one
  slower for less than that, link both with that function at the same place.
- **One length for all calls.** The processor then guesses every jump, which hides what code with more of them costs.
  `lengths.js` draws the length for each call unless told otherwise.
- **Which processor.** Lines set by times of one that is no [target](../../spec/abi.md#1-the-puck-abi) need a
  second look on a target. On Intel processors before Ice Lake, `popcnt` waits for the old value of the register that
  it writes, which Zen does not.
- **Two kinds of core.** On the Steam Machine processors 0 and 4 (with 6 and 10) run at 4.84 GHz, the others at 3.2 to
  3.5. Cycles agree between them, nanoseconds do not. `puckc measure` picks a fast one; hold everything else with
  `taskset`.
- **Lines not proved yet.** `bootstrap/seed/lines` belongs to the seed. A compiler with other sources proves the lines
  anew in its first build, which can take longer than the build. `whole.sh` gives each side its own.
- **Counts of a workload.** `puckc measure` compiles with them, a program has none, and the code can differ.
- **The place of a function.** Rows of code that is equal instruction for instruction moved by 6 % between two trees,
  in every process. Compare the code with `puckc ask` before believing a small row.
- **Other work.** Run the timings alone on the machine, and take the least of several turns.
