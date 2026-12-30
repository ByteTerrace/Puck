# TwinTrial

The test program shares [function comparisons](../../src/compiler/whole/twinfunctions.puck) and
[ranking](../../src/compiler/whole/similar.puck) with `puckc ask --alike`. Run these lines together in
PowerShell in the checkout. The error mode belongs to the process launching the tests and its children.

```powershell
Add-Type -TypeDefinition 'using System.Runtime.InteropServices; public static class TrialProcess { [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint flags); }' -ErrorAction Stop
$null = [TrialProcess]::SetErrorMode(0x0001 -bor 0x0002)
out/tool/puckc.exe link --root tests/twins/twins.puck src/puckc src/compiler src/std src/host/gates.puck src/host/faults.puck src/host/store src/host/installs.puck src/host/terminal.puck src/host/letters.puck src/host/test-root/root.puck src/host/win src/system/win/stops.puck --platform windows --out-file out/relay/twins.exe --cores 2
if ($LASTEXITCODE -ne 0) { throw 'link failed' }
out/relay/twins.exe sample
out/relay/twins.exe files tests/twins/renamed.puck
out/relay/twins.exe source src tools worlds
out/relay/twins.exe puckc tools games node host-windows host-linux host-web launcher system-memory net channel
```

`games` reads each world in its own program. Other names come from Systems. The test program uses at most two threads. For a smaller comparison, give `files` followed by files or folders that form one program. The standard library is available to imports. An unknown argument, an incomplete parse, a stopped draw or no pairs fails the comparison. Read partial output even on failure.

The sample fails if it loses a proof, a refutation or the single pair of loop updates. The negative control changes only the answer at 1234567. The second file should produce one proved pair on draws despite renamed records and a swapped argument. The open versus closed upper endpoint distinguishes the third function.

## Reading a pair

Rank is within one run, with library crossings first and then the smaller size in tokens, steps or operations in the update. Size estimates savings before the cost of calling a shared helper. Source and lowered runs have separate ranks. An item probes only earlier members of its digest buckets. A fresh process rebuilds the index.

* `source` compares member declarations, literal tables in order, same-named constants with matching right sides, function bodies with parameter names removed and repeated conditions within one function. Different local names, constant expressions with the same value and changes of representation can hide a copy. A repeated test may concern a changed value or run on another path.
* `steps` combines SSA producers after the passes. Calls retain their target. Control and effects retain order. `draws` uses the interpreter on lowered integers and booleans up to 64 bits or one byte view. Lanes can hide different source contracts or flatten different structs. Up to four arguments are permuted. Constant observations alone give no hit.
* `turn` compares the update of one carried value at a back edge, cutting at a load, lookup or call. The suffix after `@` gives the step and the parameter. Two binary operations are required. Expressions past ten levels, updates across several branches and updates depending on other carried values can be missed. Matching updates say nothing about seeds, element order or even what the element represents.
* Only `proved` compares every input of the indicated lowered scalar computation, for one pairing of arguments. It needs one region, at most 128 steps and a supported circuit. `refuted` gives raw input bits as left slot / right slot = value. Recheck source constraints before using a witness. Every other case stays `open`, including source and loop hits. No stage decides whether two policies should change together.

## Replaying the corpus

For the top-five comparison, unpack the `.puck` files under `src`, `tools` and `worlds` from each parent
tree into `out/relay/history/<revision>`. Omit the trailing `^` in the directory name only. For example,
in PowerShell 7.4 or later, from the checkout, with a new output directory for each revision, run

```powershell
$parents = (Import-Csv tests/twins/history.tsv -Delimiter "`t").'parent tree' | Sort-Object -Unique
foreach ($tree in $parents) {
  $folder = "out/relay/history/" + $tree.TrimEnd('^')
  $null = New-Item -ItemType Directory -Path $folder -ErrorAction Stop
  $paths = git ls-tree --name-only $tree -- src tools worlds | ForEach-Object { ":(glob)$_/**/*.puck" }
  git archive $tree -- $paths | tar -x -C $folder
  if ($LASTEXITCODE -ne 0) { throw $tree }
}
out/relay/twins.exe history
```

Each shared row asks about the left function and looks for the right one. The three columns show
the rank by behavior, by words and types, and by both. A dash means the right function missed the
first five. The denominator includes shared rows that do not name two functions. The four controls
do not count toward it.

All source functions compete. Behavior includes normalized body matches in every revision. The test
also tries lowering the program slices that recorded no diagnostics or stopped draws in `programs.tsv`.
Like `ask --alike`, the ranking uses lowered evidence only for functions with comparable written
parameter types and the same written result. Both use the name lookup reader and skip source rewrite rules.
The output marks pairs where both functions lowered. A parse gap or a failed lowering makes the run
fail even though it prints the available results. Older sources can use language features the current
compiler no longer accepts.

The partial replay found the right side in the first five for 4 of 38 shared rows by behavior (2 wrong
shown), 9 by words and types (11 wrong shown), and 10 by both (11 wrong shown), with every hit at rank 1.
Only 27 rows named two functions. Only rows 13–15 supplied lowered instructions for both sides. Rows 8, 16
and 17 matched by normalized body alone in the behavior search. The combined search kept all four behavior
matches.

Four trees had parse gaps, and three others used the old `room` operation in their program slices.
These counts describe the evidence available from this replay. They cannot measure what a compiler
that accepts all the historical programs would find.

[history.tsv](history.tsv) distinguishes shared work, including extractions where the callers differ, from controls. Paths omit `.puck`. A phrase in place of a name locates a fragment. The date is the earliest traced coexistence in the paths or their predecessors, with the initial tree marked separately.

Read the indicated parent with `git archive` into a separate directory under `out/relay`, keeping `src` and any `tools` and `worlds` directories. Run the same executable from that directory, giving `source` those folders. The lowered run uses `files` with the program paths in [programs.tsv](programs.tsv). A missing module prevents conclusions about its pairs even when other modules still yield matches. The two programs at `5d384ae9c5` each have a `Replays` module and need separate runs. Neither checked both readers. A dash means no candidate in the output. If the program failed, an absent pair is inconclusive. Source matches stay open unless the lowered comparison independently settles the pair.

For the day column, group the two paths of every row with the same date and revision into one source run. Use the historical names under `src/compiler/anew` for cases 4–6 and 31, and `bitsets` for `bitwords` in cases 13, 37 and 38. The runs for the bit sets and patterns include the standard library and the HTTP control check includes both `src/std` and `src/stub`. Cases 37 and 38 share the early bit set run. Day ranks refer to these slices. Only the day rows in [programs.tsv](programs.tsv) also tried lowering. The first snapshot cannot establish that either side predated the other.

[review.tsv](review.tsv) gives one judgment per pair at the head of the combined lowered ranking. An independent test oracle counts against sharing even if it computes the same answer. For updates, the judgment concerns the update alone.
