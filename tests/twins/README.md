# TwinTrial

A standalone experiment. Run these lines together in PowerShell in the checkout. The error mode belongs to the process launching the trials and its children.

```powershell
Add-Type -TypeDefinition 'using System.Runtime.InteropServices; public static class TrialProcess { [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint flags); }' -ErrorAction Stop
$null = [TrialProcess]::SetErrorMode(0x0001 -bor 0x0002)
bootstrap/seed/puckc.exe link --root tests/twins/twins.puck src/puckc src/compiler src/std src/host/gates.puck src/host/faults.puck src/host/store src/host/installs.puck src/host/terminal.puck src/host/letters.puck src/host/test-root/root.puck src/host/win src/system/win/stops.puck --platform windows --out-file out/relay/twins.exe --cores 4
if ($LASTEXITCODE -ne 0) { throw 'link failed' }
out/relay/twins.exe sample
out/relay/twins.exe files tests/twins/renamed.puck
out/relay/twins.exe source src tools worlds
out/relay/twins.exe puckc tools games node host-windows host-linux host-web launcher system-memory net channel
```

`games` reads each world in its own program. Other names come from Systems. The trial limits its crew to four. For a smaller comparison, give `files` followed by files or folders that form one program. The standard library is available to imports. An unknown argument, an incomplete parse, a stopped draw or no pairs fails the trial. Read partial output even on failure.

The sample fails if it loses a proof, a refutation or the single pair of loop updates. The negative control changes only the answer at 1234567. The second file should produce one proved pair on draws despite renamed records and a swapped argument. The open versus closed upper endpoint distinguishes the third function.

## Reading a pair

Rank is within one run, with library crossings first and then the smaller size in tokens, steps or operations in the update. Size estimates savings before the cost of calling a shared helper. Source and lowered runs have separate ranks. An item probes only earlier members of its digest buckets. A fresh process rebuilds the index.

* `source` compares member declarations, literal tables in order, same-named constants with matching right sides, function bodies with parameter names removed and repeated conditions within one function. Different local names, constant expressions with the same value and changes of representation can hide a copy. A repeated test may concern a changed value or run on another path.
* `steps` combines SSA producers after the passes. Calls retain their target. Control and effects retain order. `draws` uses the interpreter on lowered integers and booleans up to 64 bits or one byte view. Lanes can hide different source contracts or flatten different structs. Up to four arguments are permuted. Constant observations alone give no hit.
* `turn` compares the update of one carried value at a back edge, cutting at a load, lookup or call. The suffix after `@` gives the step and the parameter. Two binary operations are required. Expressions past ten levels, updates across several branches and updates depending on other carried values can be missed. Matching updates say nothing about seeds, element order or even what the element represents.
* Only `proved` compares every input of the indicated lowered scalar computation, for one pairing of arguments. It needs one region, at most 128 steps and a supported circuit. `refuted` gives raw input bits as left slot / right slot = value. Recheck source constraints before using a witness. Every other case stays `open`, including source and loop hits. No stage decides whether two policies should change together.

## Replaying the corpus

[history.tsv](history.tsv) distinguishes shared work, including extractions where the callers differ, from controls. Paths omit `.puck`. A phrase in place of a name locates a fragment. The date is the earliest traced coexistence in the paths or their predecessors, with the initial tree marked separately.

Read the indicated parent with `git archive` into a separate directory under `out/relay`, keeping `src` and any `tools` and `worlds` directories. Run the same executable from that directory, giving `source` those folders. The lowered run uses `files` with the program paths in [programs.tsv](programs.tsv). A missing module prevents conclusions about its pairs even when other modules still yield matches. The two programs at `5d384ae9c5` each have a `Replays` module and need separate runs. Neither checked both readers. A dash means no candidate in the output. If the program failed, an absent pair is inconclusive. Source matches stay open unless the lowered comparison independently settles the pair.

For the day column, group the two paths of every row with the same date and revision into one source run. Use the historical names under `src/compiler/anew` for cases 4–6 and 31, and `bitsets` for `bitwords` in cases 13, 37 and 38. The runs for the bit sets and patterns include the standard library and the HTTP control check includes both `src/std` and `src/stub`. Cases 37 and 38 share the early bit set run. Day ranks refer to these slices. Only the day rows in [programs.tsv](programs.tsv) also tried lowering. The first snapshot cannot establish that either side predated the other.

[review.tsv](review.tsv) gives one judgment per pair at the head of the combined lowered ranking. An independent test oracle counts against sharing even if it computes the same answer. For updates, the judgment concerns the update alone.
