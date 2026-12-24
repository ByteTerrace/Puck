# Checking again after a save

Prototype `4364cb734ef00e06dd62f6cebba5c3465a4aec1e` on `meanings-astra`.
Paths start in `experimental/vNext`. Short compiler paths start in `src/compiler`.
Lines refer to the prototype except where marked **base** (`1f01342914`).

**Give each reader the smallest answer it can observe.** For a call there
are at least four questions. Does this spelling still find that declaration?
What may I assume about the call? What does it compute if I run it now?
May I take its code, and which code did I take? A single digest of the
callee either invalidates too much or misses a change.

## What happens today

* `src/puckc/running.puck:347–379,391–428,517–526` hashes paths and contents
  together with SHA-256 and waits for a stable look. Each edit opens and
  closes a fresh library, session and build. The running plans and layouts
  survive. The checked modules last **one build**. The watcher reads
  files separately from compilation.
* `src/compiler/sessions.puck:242–247,543–595,831–876,1314–1328` parses each
  source, orders imports and checks interfaces, modules and worlds.
  `src/compiler/checker/checker.puck:382–455` checks heads and bodies,
  then solves recursion, escaping views and effects together.
  `src/compiler/checker/types.puck:1–14,287–328` already interns structurally,
  including a version without range spellings. Row numbers depend on insertion order.
* `src/compiler/checker/workings.puck:73–88,105–116,484–516` discovers
  imported functions for constants and evaluates code. `sessions.puck:640–712`
  can throw away the first check, merge reachable PIR, print it and ask
  again. A constant can depend on code behind an unchanged signature.
* `src/compiler/checker/faces.puck:40–73,347–359,523–561,576–630` exports
  names in order, facts with their wording, typed values as lanes and
  pooled text, exact numbers as ratios **and source**. In
  `src/compiler/checker/imports.puck:615–637` even the choice of how to
  read a fraction depends on spelling and flags. `src/compiler/interfaces.puck:25–26,736–789`
  reads and writes PUCKIFC v13, computing layout as it goes. Its bytes
  include both meaning and presentation. Export order fixes ordinals
  (`spec/plan.md:22–34`).
* **Base** `src/compiler/sessions.puck:865–883,925–929` already read every
  module's bytes for `tell_open` into session memory. Only the stack
  descriptor went away. `src/compiler/checker/imports.puck:60–104,419–456`
  read them again per importer, including implicit imports and type owners,
  then built local rows. Base already reset scratch between imports.
  The earlier 2.2 GB diagnosis predates this change.
* `src/compiler/measured.puck:182–242` numbers values by encounter after
  passes. `facts` folds ops, modes, traits, result types, operands, regions
  **and symbol text** into 64 bits. Only `same` includes numbers.
  `src/puckc/gathered.puck:350–389` groups by hash alone. For reuse start
  instead from `src/compiler/meanings.puck:69–98,108–166` and
  `alterations.puck:248–278`, which separate a body from symbols in first-use
  order. Their 64-bit comparison deliberately skips stop text.
* `src/compiler/linker.puck:244–276,408–423,520–554` already keeps
  relocatable pieces per symbol during a link, reuses the lower ISA where
  permitted and compares bytes and fixups when joining versions.
  `src/puckc/twice.puck:12,40–97` (`hashes`) clears two outputs, varies
  the table seed, compares linked compiler bytes and world heads and counts.
  This tests determinism. Neither run exercises reuse from the other.
* `src/puckc/builds.puck:66–73,88–99,146–216` finds a product by part
  and effective numbers in memory. On disk it hashes the compiler executable,
  OS, module name, given bytes, prior layout, settled flag and names and
  **source digests** of reached modules and all interfaces. A hit requires
  a readable record and object files present. `src/puckc/building.puck:78–83`
  separately verifies objects read for resume. Here the paths are
  `<out>/c` and `<out>/o` for compose, or `<out>/run/<families>/c` and
  `objects` for play. A comment alone can miss the product cache.

## The first cut

Keep the one decoded interface with the bytes it borrows, in the checked
module's arena. `sessions.puck:85,210–217,571–598,867–874` publishes a
read-only singleton view to readers of a checked part. Empty still means
only the name is known. The contract alias sees the same rows. The
implementation stays hidden. Failure to allocate or decode aborts the check.
There is no key to collide, no lookup by address and no global owner.
At handover only PIR can still be taken. No reader may follow a view
after the producer's arena closes.

`checker/imports.puck:59–103,409–446` still translates types, binds local
names and materializes functions, parameters and loans. `checker/conforms.puck:30–61`
shares both reads. `src/puckc/builds.puck:238–267,333–347` reuses the
ordinary interface and looks up external ordinals in shared rows. A version
checked with world numbers gets its own reading. Independent readers remain,
including `worlds.puck:1588–1595` and `src/puckc/answers.puck:186–200`.
Answers changes type homes, so sharing its writable copy would be wrong.

For **rename, equal constant and body edit alike**, this removes the import
decodes within each check. All modules are still checked and text still
controls the product cache. There is no claim of meeting 100 ms.

### Evidence

With `PUCK_MEMORY=1`, the base seed linked the changed compiler, then the
trial linked exactly those sources. Byte comparison matched all 6,659,584
bytes (SHA-256 `1896da66ec5f281a7cc552f029983d499848976d907bd58885d06243a7b564c9`).

| After checking those sources | Seed | Trial |
|---|---:|---:|
| Checked interfaces | 354 | 354 |
| Entries in `Checking.modules` | 10,250 | 10,250 |
| Local `Checking.functions` rows | 182,920 | 182,920 |
| Arena bytes in use | 2,682,159,189 | 2,682,224,021 |
| Arena bytes held | 3,160,342,528 | 3,149,004,800 |

The trial reports 354 shared descriptors (53,808 bytes) and 84,061 type
rows (`src/puckc/memorymap.puck:360–365`). The 10,250 entries include
implicit lookups and exclude discarded attempts. For a lower bound, count
distinct explicit (importer, import) pairs in the link inputs. All 3,222
resolve within the 354 modules. For example, 189 modules import Pir.
Each pair required a decode on the old path, on top of the 354 export
checks. Hence **at least 3,576 reads down to 354** by construction.
These are inferred counts.

Memory in use rose by 64,832 bytes. The drop in held pages is one
observation. Both runs compile the changed tree, so this comparison omits
the cost of adding Interfaces to Checking's own public types. Local
function and parameter arrays still reserve 149,410,816 bytes together.
Neither peak working set nor speed was measured.

I linked four versions of a diamond with each compiler. Each seed/trial
pair matched all 2,560 bytes. Each trial retained 11 interfaces for 25
module references. In particular, Left and Right both consume Shared's
one reading. These are fresh links, so the table tests byte preservation
across edits without claiming reuse between them.

| Cumulative edit | Bytes differing from the preceding executable |
|---|---:|
| Original | — |
| Rename a local and the exported function at both calls | 0 |
| Replace typed 4 by a call to another module | 0 |
| Change addition to subtraction inside Shared.advance | 4 |

The seed refused a different fixture that called through an implemented
interface (`PIR09`, unlinked Way). I used direct calls for the link
comparison and checked conformance with the existing cases. The link
refusal is unresolved.

## One record, several readers

Keep one record per question with its kind, subject, direct input, ordered
reads (question and answer observed), result and the revisions last
checked and last changed. A name or last session's slot helps **find**
a record. Only matching inputs and reads justify reuse. Different records
can point at one result. A file move changes the source map. A function
rename changes lookup. Neither has to change the work behind the answers.

### Which bytes count

Use SHA-256 as in `src/compiler/images.puck:118–122`. Write a versioned
domain tag per row below, fixed-width little-endian integers, counts before
lists, lengths before strings, explicit option tags and digests of children.
Sort sets by canonical bytes. Keep language order for everything ordered.
Never hash a struct dump, pointer, timestamp, task order, hash bucket or
intern number. The hardest cost is repeatedly walking values to make IDs
stable. Hash each immutable result once as it is made and compare local
interned handles on a save.

| Result | Inputs and limits of equality |
|---|---|
| Source and syntax | Hash exact bytes for reading. Keep token kinds, spellings and parsed structure. The parser observes line breaks, gaps and columns (`grammar.puck:297–316`), so reparse changed files before stripping trivia. Keep paths, comments, positions and doc links in a separate map keyed to this revision. |
| Bound declaration | Preserve operators, literals, modifiers and binding structure. Number parameters, locals and type variables by binder. Number distinct free references by first use, storing a separate ordered binding table. Include the equality pattern of uses. Re-resolve names before reusing a changed binding. Ignore independent declaration order here. |
| Interface | Index (namespace, spelling) to candidates separately from the normalized contract of each export. Include nominal identity, type arguments, layout, defaults, ranges, normalized facts, named argument labels, effects, retained views, shader limits, flags and generic choices. Keep an ordered export vector for writing, ordinals and conformance. Keep fact wording with diagnostics and wire output. |
| Constant | Key evaluation on the bound expression, expected type, numbers, mode and code and values actually read transitively. Return canonical type and bits including lengths, lanes, tables and referenced text bytes. For exact numbers use a reduced signed ratio and every precision or conversion distinction. Until exact imports consume this directly, keep their spelling too. |
| Checked function | Given the bound body, instantiation, surrounding constraints and observed answers, return checked PIR, proof obligations, calls and summaries. Expose range, effect and escape results separately. Anchor diagnostics by syntax role and rebuild their text and locations. Start with successes only. |
| PIR and optimized PIR | Use the walk of `Meanings` with the full fields of `pir.puck:224–252,307–329,416ff`. Encode local value/region numbers, shapes, pushes, bounds, effects, conventions, immediates, tables and ordered symbol slots. Track targets separately. Include specialization, optimizer rules, decisions and every body consumed. Split marks and profiling data only where unused. |
| Native piece and final product | Key a relocatable `Linker.Piece` on optimized PIR, ABI, OS, ISA, features, flags and referenced lowering facts. Store bytes, literal pool, symbolic fixups, stack, unwind and fault data. Rebind and place in clean-build order. Key image, shader and plan assembly separately on actual inputs including bindings, layouts, roots, numbers, prior state and migration status. |

An exported rename with updated calls can keep the same checked code and
machine instructions. Linkage, fault strings, documentation and PUCKIFC
can still change. Treat embedded names or places as data with relocations,
or invalidate the enclosing piece until separated. Preserve observable
identities (distinct cells, addresses, foreign names, magic entry points,
state lineage). Sharing a code template must never merge two symbols just
because they have the same body. Sorting all declarations would change
layouts and exports.

### When to stop

On a save take one immutable snapshot, reconcile module membership and
parse the changed files. Run separate documentation and link checks.
Match by binding first. On a cold start find candidates by bound form.
If two declarations look alike, keep distinct bindings. Ambiguity costs a miss. Local capture,
shadowing, a new overload or a missing import must fail the old proof.
A successful lookup reads the relevant candidate sets, including empty
higher-priority ones, methods through type owners, implicit modules and
interface implementations. Record broad scope reads wherever enumeration
or diagnostics need them.

For example, both `let x = F(n = a) return x` and
`let y = G(n = a) return y` can yield the same body with one call slot,
one argument and one local. Only resolution sees F or G. The checker
reads the slot's contract. The linker gets its current target. If the
slot is inlined the optimizer reads its body too. This way even a change
to a different callee with an identical contract can skip type checking
without calling the old callee. In a recursive group the call graph
itself is also an input.

Demand the running roots and diagnostics of all named modules. Validate each old read
in execution order once per revision. At the first difference rerun the
consumer and **replace** its read list, even if its answer stays equal.
The rest of the old reads may belong to a branch that no longer runs.
An unchanged answer retains its change revision and stops propagation.
If a verified answer was evicted, materialize it only on demand. Avoid
walking all of std on every keystroke by tracking revisions of the input
groups actually read, including std edits and name shadowing.

For example, after changing `4` to `Arithmetic.twice(n = 2)`, check the
producer and run the call. The typed value is still 4. Keep consumers,
but record the new edge to `twice`. Changing its multiplier to 3 must
now reach them. A runtime caller reads the contract, a constant evaluator
also reads executed bodies, and an optimizer reads the inline decision
even when it says no. A smaller callee or another caller can flip it
(`inliner.puck:78–100,148–203,489–515`). Track caller counts and incoming
ranges too. Until those reads are explicit, rerun the merged pass and
compare its outputs per function.

The objection to function granularity is that recursion, effects,
escapes and shader packing cross functions. Keep such passes whole first.
When splitting them, recompute affected strongly connected components to
a fixed point, including components split or joined by an edited edge.
Encode a recursive group from a designated root in first-reference order
with local back references. Hash this finite description.

### Keeping it small and safe

Keep records, shared types and results in a long-lived session. Copy out
self-contained results before releasing each check's scratch. Pin old
snapshots only for active readers. A `Checker.Checked`
borrows its tree and imports and is unsuitable as a durable result.
First store reads in packed arrays of pairs of 32-bit handles, about 82 KB
for 10,250 edges before indexes. Intern digests separately. Evict cold
bodies and pieces by bytes. Count edge bytes, arena high water, hashing
and validation time and avoided executions. Skip caching cheap queries
if validation costs more.

On disk store a small action index pointing at immutable content, with
a manifest committed atomically after its blobs. Version every stage and
start with the exact compiler build and options as a conservative namespace.
Use a common verified toolchain identity before sharing across host builds.
Share target-independent products across machines first. Share native
pieces only for matching targets. Keep the index local until writers are
trusted and authenticated. A content digest alone cannot certify that
somebody else's compiler used the right inputs. The cost of remote hits
can exceed recomputation. Keep the network off the critical path.

The proof is by dependency order. For a deterministic computation, the
same direct inputs and the same sequence of observed answers force the
same branches and result. This requires all reads to go through tracked
accessors. An unchecked table read breaks the proof. Fall back to a larger
key or clean work for untracked paths. Publish only complete successful
snapshots. An edit during compilation supersedes publication. A failed edit
retains the last accepted world and gets fresh errors.

Use digests as indexes. Compare canonical witnesses byte for byte on
interning and before treating two candidates as equal, recursively through
their children or already verified handles. Keep the input witness with
the record. Validate schema, lengths, target, dependency manifest and
blob digest on load. Missing evidence or corruption means a miss. Equal
digest and unequal bytes means quarantine the bucket and its dependents,
report it and rebuild without those entries. Never overwrite a conflicting
object. A digest-only remote reference has no exact equality witness.
Require one or rebuild locally. Force collisions in tests by replacing
the index with a constant.

## Order of work

1. **Share decoded interfaces** (here). Track reads and bytes held.
   Next split the imported signature from the local function record.
   Bind names eagerly and build parameters and loans on first use.
   Measure materialized rows, including use by generic selection and diagnostics.
2. **Keep the snapshot open in `Running.edit`.** Feed the watcher buffers
   into it, separate location and comment checks, then reuse complete module
   results with a conservative trace of imports, constants, settings and
   layouts. Check moves and pure trivia against counts of parsed files,
   executed checks and emitted pieces. Retain the current product key until
   every input to emission has an explicit replacement.
3. **Split lookup, contract, value and body.** First cut off consumers of an
   equal constant. Record failed lookups too. Compare bound skeletons on
   rename. Require zero body checks on capture-free renames, with only
   lookup and metadata refreshed. Keep replaying old and new keys in
   parallel on a validation machine before trusting a narrower key.
4. **Check bodies separately.** Preserve whole passes where needed. Measure
   rechecked bodies and changed summaries. Cache pieces before placement in
   `Linker.piece`. Require a private body edit with stable assumptions to
   emit just its piece per necessary ISA. Count changed inline decisions
   separately. Continue full deterministic placement initially.
5. **Persist the expensive results.** Start with interfaces and native
   pieces. Measure cold build overhead, warm starts, eviction and disk bytes.
   Add shared reads only after independent rebuilds agree on two machines.

## What changed the design

* Rust's [red-green work (2017)](https://github.com/rust-lang/rust/issues/42293)
  separated tracking from retaining more results. Its
  [compiler guide (consulted 2026)](https://rustc-dev-guide.rust-lang.org/queries/incremental-compilation-in-detail.html)
  identifies stable hashing as a major slowdown. [Rust 1.52.1 (2021)](https://blog.rust-lang.org/2021/05/10/Rust-1.52.1/)
  records a silent miscompile exposed by fingerprint verification. Recompute
  hits in validation builds and compare the results.
* [Salsa in rust-analyzer (2023)](https://rust-analyzer.github.io/blog/2023/07/24/durable-incrementality.html)
  could spend about 300 ms validating standard library queries alone.
  Give unchanged groups a fast path and count validation separately.
* Mokhov, Mitchell and Peyton Jones,
  [Build Systems à la Carte (2018)](https://www.microsoft.com/en-us/research/wp-content/uploads/2018/03/build-systems-a-la-carte.pdf),
  distinguish verifying traces from traces that recover outputs.
  Skipping straight to transitive source hashes loses early cutoff at
  intermediate values. Keep the direct reads even for disk hits.
* [Bazel 3.4 (2020)](https://docs.bazel.build/versions/3.4.0/remote-caching.html)
  separates action metadata and content. Concurrent input changes and
  untracked tools can publish bad hits. Freeze inputs and name the toolchain.
* [GHC 9.15 guide (2026)](https://ghc.gitlab.haskell.org/ghc/doc/users_guide/separate_compilation.html)
  describes declaration fingerprints in interface files and the case where
  C inlines through B and depends on A though B's interface stays the same.
  Record the actual body provider.
* [Zig's Matthew Lugg (2026)](https://mlugg.co.uk/posts/incremental-compilation-internals/)
  separates type, value and body analysis. An unchanged reference graph
  cost about 30 ms of a 37 ms update. Track changes to references separately
  from changes to instructions. In-place linker slack also changes layout,
  a poor fit for our byte comparison.

## How to check the next cut

After **each** edit compare a warm build with a fresh build of the same
snapshot, compiler, flags, target and previously accepted plan and layouts.
Start the clean run with just those prior objects and no action records.
Compare exit status, ordered diagnostics and edits, interface and layout
bytes, PIR with marks restored, both images, shaders, plans and executable.
Compare the referenced object set by bytes, excluding unrelated old objects.
Check work counts separately. A clean fallback can hide a missed reuse.

Exercise rename and capture, file moves and reorderings, comments that
alter adjacency, typed and exact equal constants, changed transitive
evaluator bodies, a rejected edit followed by a fix, a newly visible
method, changed ranges and borrowed views, recursion, inlining thresholds,
migration and world overrides. Include restart, reversal, missing blobs,
truncation and forced collisions. Vary scheduling and hash seeds. Save
the entire edit prefix and first different read on failure. Require zero
byte mismatches before enabling a path.

## Reproduction and work for the other machine

Use PowerShell 7 from `experimental/vNext` in a fresh checkout of this
branch. Use fresh output names. Check load and leases before each command.
The wrapper requires 12 GB free.

```powershell
function Invoke-CompilerStep {
  puck lease list
  $load = puck lease load
  $load
  if ("$load" -notmatch 'freeRAM=([0-9.]+)GB' -or [double]$Matches[1] -lt 12) { throw 'Check free memory' }
  puck lease heavy --holder meanings-astra -- @args
  if ($LASTEXITCODE) { throw "Compiler exit $LASTEXITCODE" }
}
$seed = 'bootstrap/seed/puckc.exe'
$trial = 'out/trial.exe'
$parts = @(
  'src/puckc', 'src/compiler', 'src/std', 'src/stub/gates.puck', 'src/stub/faults.puck'
  'src/stub/cas.puck', 'src/stub/installs.puck', 'src/stub/terminal.puck'
  'src/stub/test-root/root.puck', 'src/stub/win'
)
$check = @(
  'src/compiler', 'src/puckc/builds.puck', 'src/puckc/shell.puck', 'src/stub/win/os.puck'
  'src/stub/gates.puck', 'src/stub/faults.puck', 'src/puckc/memorymap.puck', 'src/puckc/columns.puck'
)
New-Item -ItemType Directory -Force -Path out | Out-Null
Invoke-CompilerStep $seed check @check
$env:PUCK_MEMORY = '1'
Invoke-CompilerStep $seed link @parts --platform windows --out $trial
Invoke-CompilerStep $trial link @parts --platform windows --out out/again.exe
$env:PUCK_MEMORY = $null
function Compare-BuildBytes($a, $b) {
  if (-not [Linq.Enumerable]::SequenceEqual[byte](
    [IO.File]::ReadAllBytes((Resolve-Path $a)), [IO.File]::ReadAllBytes((Resolve-Path $b)))) {
    throw "Different bytes in $a and $b"
  }
}
Compare-BuildBytes $trial out/again.exe
Invoke-CompilerStep $trial check @check
$cases = @(
  'cases/implements.puck', 'cases/refused/N014-other-order.puck'
  'cases/refused/N004-behind-an-interface.puck', 'cases/refused/E012-platform-interface.puck'
)
Invoke-CompilerStep $trial check --each @cases
$pairs = foreach ($line in (rg --no-filename -g '*.puck' '^(raw module|module|import) ' @parts)) {
  if ($line -cmatch '^(?:raw )?module (\w+)') { $owner = $Matches[1] }
  if ($line -cmatch '^import (\w+)') { "$owner $($Matches[1])" }
}
($pairs | Sort-Object -Unique -CaseSensitive).Count
```

Both checks here passed 100 examples and 21 properties on 70,821 inputs
in the interpreter and ISA 1 and 2. All four interface cases passed.

To repeat the diamond comparison in the same shell, use the two compilers
above. The fixture lives under `out`.

```powershell
$original = @'
module Arithmetic
export fn twice(n: u32) -> u32 { return wrap(n * 2) }

module Shared
import Arithmetic
export const limit: u32 = 4
export fn more(n: u32) -> u32 { let value = wrap(n + limit)
  return value }

module Left
import Shared
export fn a(n: u32) -> u32 { return Shared.more(n = n) }

module Right
import Shared
export fn b(n: u32) -> u32 { return wrap(Shared.more(n = n) + Shared.limit) }


module Door
import Right
export fn step(n: u32) -> u32 { return Right.b(n = n) }

raw module Main
import Left
import Door
entry(start: ptr) -> u32 { return Door.step(n = Left.a(n = 2)) }

'@
$renamed = $original.Replace('value','result_here').Replace('more','advance')
$equal = $renamed.Replace('limit: u32 = 4','limit: u32 = Arithmetic.twice(n = 2)')
$edits = @($original, $renamed, $equal, $equal.Replace('n + limit','n - limit'))
$env:PUCK_MEMORY = '1'
foreach ($i in 0..3) {
  Set-Content "out/edit$i.puck" -Value $edits[$i].Replace("`r","") -Encoding utf8NoBOM -NoNewline
  Invoke-CompilerStep $seed link "out/edit$i.puck" --platform windows --out "out/seed$i.exe"
  Invoke-CompilerStep $trial link "out/edit$i.puck" --platform windows --out "out/new$i.exe"
  Compare-BuildBytes "out/seed$i.exe" "out/new$i.exe"
}
$env:PUCK_MEMORY = $null
Compare-BuildBytes out/new0.exe out/new1.exe
Compare-BuildBytes out/new1.exe out/new2.exe
```

**Only on the other machine**, after the commands above, run the following.
The comparisons cover both directory membership and bytes. Product index
paths in `c` differ because the compiler executables differ.

```powershell
Invoke-CompilerStep $seed compose worlds --out out/base-worlds
Invoke-CompilerStep $trial compose worlds --out out/new-worlds
foreach ($folder in 'o','w') {
  $a = "out/base-worlds/$folder"
  $b = "out/new-worlds/$folder"
  $files = Get-ChildItem $a -File -Name
  if (Compare-Object $files (Get-ChildItem $b -File -Name) -CaseSensitive) { throw "Different files in $folder" }
  foreach ($file in $files) { Compare-BuildBytes "$a/$file" "$b/$file" }
}
Invoke-CompilerStep $trial check --each cases
Invoke-CompilerStep $trial hashes
Invoke-CompilerStep $trial states
Invoke-CompilerStep $trial seed --make out/first
Invoke-CompilerStep out/first/puckc.exe seed --make out/second
foreach ($file in 'puckc','puckc.exe') { Compare-BuildBytes "out/first/$file" "out/second/$file" }
```

Expect identical objects and world heads, unchanged diagnostics and state
digests, deterministic builds under both table seeds and a fixed point on
both targets. `seed --make` leaves the tracked seeds alone. Also compare
`Invoke-CompilerStep $seed plant src/compiler` and
`Invoke-CompilerStep $trial plant src/compiler` for the same findings.

On a quiet machine alternate `Invoke-CompilerStep $seed times --runs 1`
and `Invoke-CompilerStep $trial times --runs 1` seven times. Record load,
median and range by stage. Inspect any `SLOWER` lines even if the command
returns 1. Expect fewer decodes in check. Emission should be unchanged.
`src/puckc/timing.puck:30–55,100–134,191–250` takes minima across
runs, edits a buffer and opens a new session. Its `edit-const` changes
0.3 to 0.31. It measures neither equal values nor save-to-running latency.

None of these other-machine checks, timings, Linux execution, cache
persistence or cross-machine reuse were verified here. The tracked seed
is unchanged.
