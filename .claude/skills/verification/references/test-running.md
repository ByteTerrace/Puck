# Running and writing tests

The procedures for `puck test`, coverage and writing a law. A lane runs none of
them (AGENTS.md, "Code first, verification after"); the lead does, once per
batch. [The skill](../SKILL.md) routes here.

## Running `puck test`

`puck test` boots a World, so it is the lead's:
`puck test <source> --filter '<test-name-or-glob>' --reproduce --jobs 1`.
Repeat `--filter` for alternatives; generated world names and authored test
names both match, and the verb reports the skipped count. The same selection
governs `--record` and `--compare`. The lead runs full suites once per batch.
`puck sweep` does not run while the debug world is not validated: its only
plan, `worlds/debug/sweep.json`, runs the debug world's tools and its
`worlds/debug/*-tests.puck` scenarios whatever `--world` names, so no sweep
exists for the gallery until a gallery plan does.

A change to simulation state stays deterministic. `puck test --reproduce` shows
recorded input reproduces every authority from its checkpoint in the same
worker, including per-tick authoritative hashes, final machine cores and
canonical exports. A differing trace names its first sampled tick and instance.
The authoritative hash folds arena rows from digests cached by `RowVersion`, so
`--reproduce` also checks every replayed tick, and the first `--workers` count
every recorded tick, against a full recompute, and every authority hash samples
one row and one segment of the cache (`[world.state.hash: stale digest ...]`,
which fails a probed leg). `differs from its full recompute in Arena` or a stale
digest means a write changed a row without moving its version, or a refold left
its segment stale; move the version at that write rather than widening the
recompute. Body continuations encode every fold; nothing caches them. Use the
test preparation and work counts beside wall time when measuring it on a shared
machine; build-lease waits are contention, and exported authority ticks exclude
the extra shutdown ticks.

`puck test` keeps a worker process alive across its scenarios and boots every
scenario in a fresh native host with its own state directory: no scenario
inherits an arena, rule latch, session allocator or input producer from the one
before it, and no document comparison decides what to share. The process's first
boot pays the one-time start-up that later boots skip, which is what the warm
worker saves. Never rewrite singleton lifetimes to reuse a provider: that
changes captive-dependency validation, caller-owned instance disposal and
child-scope singleton identity. Arbitrary factories and extensions require the
native container. `WorldTestHostLawTests` preserves the three native-container
witnesses. `TestCommandLawTests.EveryScenarioStartsPristineInItsOwnHost` checks
one host boot per scenario, replay, and that equal scenarios in one worker export
equal bytes.

`--reproduce` restores each probe's starting checkpoint into the same authority
(`WorldPersistence.RestoreReplayStart`). Drive grants and presentation clock
seeds are rebound before the restore delivers to attached sinks, and the restore
rebuilds geometry and population when the run edited their configuration.
Checkpoint restoration discards replay-only departure rollback bodies: a
committed departure otherwise keeps its source-scoped transfer id and falsely
refuses the replay as a duplicate. Session epochs reset only in this replay-start
path; a live load preserves retired epochs. A population restore rebuilds the
`placement:<id>` table from the restored entries (`WorldPopulation.Restore`),
so a companion that left with its owner after the checkpoint is named again.
The replay reads a copy of the account as it stood when its probe started. A
traveller always lands as the projection it carried
(`WorldTransferEscrow.ArrivingProfile`), so a destination never writes an owned
identity a seat at home also holds: such a write reaches home's state with no
input home recorded, and home's replay diverges in `BodyActionState` and
`BodyContinuation` on the seat that stayed. Home takes the traveller's writes
through its adoption when it returns (`AdoptHomeProfiles`).

The default bounds concurrent workers at two (one on fewer than four logical
CPUs); a run beside heavy work passes `--jobs 1`.
Workers share the per-user device caches. `puck test --cache-dir <scratch-root>`
redirects only those worker caches (reuse that root across a lane's paired runs):
the `puck test` process itself still persists compiles to the per-user
`compilations` directory (`WorldsRoot.Start`), so the compile, compiled-world and
mesh caches stay per-user until [that open item](../../../../docs/plans/open-items.md#test-runner-and-replay) lands.
An ordinary scheduled boot has no replay probe or `reproduction.json`; a fresh-process
hash comparison runs `puck test --reproduce` in a separate worker so its proof actually
compares the recorded ticks.

An interrupted run with completed preparation under `--keep` leaves runnable
generated documents. For a self-contained scenario prepared from the head being
verified, let the preparing process exit, then run `puck test
<kept>/generated/<scenario>/<source>.world.json --reproduce --jobs 1`. This uses
the same schedule and verdicts without retaining source preparation beside the
worker; keep the whole scenario directory for its companion documents and
assets. Use the authored source for tests with sibling-world expectations:
`TestWorld.ForDocument` does not carry `WorldTestForeign` metadata, whereas
`TestCommand.TryGenerateWorlds` does. Generated documents remain scratch output.

Each leg's `timing.json` separates boot, arming, authored time, export and replay;
export is included in authored time. `firstTickMilliseconds` measures the authored
phase through its first completed tick, including host-service startup on a fresh
boot. Read it beside the tick count before calling a short scenario's cost fixed.

When profiling a sweep, sample the coordinator and the simultaneous sum of its
descendants' working sets; report private bytes separately. Do not add individual
process peaks that occurred at different times. Record the full run's world count,
authority ticks, host boots and wall time, and compare all exports and manifests when
changing only the runner. Preparation can dominate coordinator memory: staged
roots used once must not retain a composed image and a scalar-origin snapshot.
Generated test compiles share persisted entries but use a source-local memory cache,
so the process-wide cache cannot retain every staged test's bytes.
Shared imports keep their origins for correct path relocation. Logs stream to
disk, and verdict reading holds only the current world's export. Replay captures
external inputs; it checks deterministic continuation from those inputs, rather
than sampling external sources twice. Keep nondeterministic negative controls in
scratch worlds, never in engine simulation logic.

## Coverage

The owner's coverage target is suspended with the other test requirements
([AGENTS.md](../../../../AGENTS.md#puck-is-pre-release)). The `coverage` job in
`azure.yml` still reports on every push to `main`, outside what deploy waits
for, and a red result is not a stop. The standing target, when the owner
restores it: the smallest set of tests that reaches 100% line coverage of live
`src/` from the CPU suites (`puck artifacts coverage`), plus a short keep-list
of invariant tests the owner approves. Dead internals, duplicates and ledgers
that nothing reaches are deleted, not tested; a product capability that nothing
calls yet is wired in, not deleted ("Unreached" is not "unwanted", AGENTS.md).

Code only real hardware reaches (a GPU, or a session's real mouse and
foreground window) goes, as a thin seam of hardware calls whose decisions are
tested apart, in `build/CoverageHardwareOnly.txt`, the one exclusion list. To
see a suite's coverage locally, run it as
`dotnet <suite>.dll --filter-not-trait Category=Gpu --coverage --coverage-output-format cobertura --coverage-output <dir>/<suite>.cobertura.xml --coverage-settings build/CodeCoverage.config`
and merge with `puck artifacts coverage --results <dir>`. A line counts where a
sequence point starts: a branch body, a lambda body on a line of its own and a
switch-expression arm are lines of their own, and a method ending in a
null-conditional call (`x?.M();`) or returning from inside a `foreach` can
leave its closing brace unhit. Code that keeps its device work in a listed file
reaches it from the CPU side through one expression (a conditional or `&&` over
a helper there), not a guarded statement.

## Writing a test

Write one only where running cannot show the behavior and the test will outlive
the next rewrite (landing bar step 3).

Prefer type enforcement when the compiler can hold the contract: a required,
non-null parameter checks every call site, where a law that scans source with a
regular expression misses some. When a scan law misses a real site, replace it
with the type and delete the scan; a law that cannot fail at a real site pins
nothing.

A law over the device-free SDF residency, tables or irradiance volume never waits
for wall time to land background work: the rig builds its fake device on a
`VirtualClock` (`FakeGpuDevice(clock:)`, `UploadModelGpu(clock:)`, `SdfMeshIrradiance.Time`)
and advances it `VirtualClock.Frame` for each frame it drives, so frame counts decide
what the budget, the upload rate and the lighting grants release. A wait for work on
the thread pool (a build, a trace's worker) is `TestLiveness`, in real time.

In xUnit v3, `Assert.Throws`, `Xunit.Record.Exception` and their async forms rethrow
the skip exception, so a test that wraps a call which can skip reports
**Skipped** instead of failing; catch it with `try`/`catch` and assert on it.

The practices that keep a law honest (its own falsifier, a control that changes
one variable, `AllocationWindow`, teardown that waits for workers) are in
[contributing](../../../../docs/development/contributing.md#verification-practices).

## Tests that create a repository

A test that creates a scratch git repository disables automatic maintenance in
it (`git config maintenance.auto false` and `git config gc.auto 0`). Commands
in the scratch repository start background `git maintenance` or `gc --auto`
that outlives the test, and through alternates or a shared object store it can
prune or repack objects another worktree on the machine still reads.
