# Timing requests

How the lead files and runs a timing question a lane's hand-back names.
[The skill](../SKILL.md#readings-and-measurement) routes here.

A lane names a timing question in its hand-back, and the lead files it with
`puck measure request`: frozen before and after
World artifacts, given explicit `--before-input-tree` and `--after-input-tree`
roots (or commits, which freeze their whole trees), the bench world, startup,
frames or sweep command, `--figures gpu-passes` or `--figures bake` and/or
numeric JSON-pointer `--metric`s, and `--decides`. `puck measure list` shows
the queue and each answered request's joint verdict; the lead's
`puck measure run` takes quiet once and drains it with ABAB pairs, reporting
one regularized Hotelling joint verdict over the figure vector (naming which
figures carry a detected change) plus per-figure medians, IQR and paired or
circular-block bootstrap intervals over runs (`--unit run`) or aligned chapters
(`--unit chapter`) via `Puck.Maths.JointComparison`. Confidence (`--confidence`,
default 0.95), diagonal shrinkage (`--shrinkage`, default 0.5), resample count
(`--resamples`, default 2000), block length (`--block-length`, default 1) and
seed (`--resample-seed`, default 1) are explicit options; fewer than three
effective units (or `<=` varying figures at `--shrinkage 0`) report
`NO VERDICT` rather than guessing. `bench frames` reads windowed boot history
or selected sweep-tour stops through the existing World launch and control
session; select GPU passes explicitly with `--gpu-pass` (exact
`world.gpu-timing` node and pass names) or every pass with `--all-gpu-passes`
(added automatically by `--figures gpu-passes`). Its full-window check reads
the required sample count from that console answer, and every stop rearms
timing so the previous view cannot supply its samples. Filing uses the same
stop and pass selection as execution and refuses unsupported pointers before
freezing. `bench startup --bake` defaults `--timeout-seconds` to 3600 s (120 s
for warm starts) and drives its census loop dynamically until `world.wait bakes`
settles, so cold-bake requests need no explicit `--timeout-seconds` to avoid
warm-start cutoffs; frozen measurement trees inside a checkout resolve the
enclosing checkout's `.claude/leases` directory so child bench and World runs
share `puck measure`'s quiet verdict rather than stamping `quiet=no`, and
`puck measure` preserves any non-quiet child verdict. See the
[measurement reference](../../../../docs/reference/cli.md#puck-measurequeued-measurement-windows).

For multi-knob variation on one build (quality settings, leap toggles), file a
designed experiment with `puck measure experiment request` instead of one A/B
pair per knob: pass `--commit` (or `--world-artifact` and `--input-tree`),
repeatable `--factor <name>=<low>|<high>` (console setting lines forwarded via
`benchmark` / `bench frames` `--setting`, CLI options starting with `--`, or
empty for the baseline level), optional `--fraction <p>` or explicit
`--generator <gen>=<a*b>` (resolution III or higher, `Puck.Maths.FractionalFactorial`),
`--figures` or `--metric`, and `--decides`. `puck measure experiment run` takes
the quiet lease once, runs randomized replicate blocks (`--repeats`, default 3;
`--seed`, default 1), excludes any replicate block containing a partial run whole
to preserve balance and orthogonality, refuses provenance mismatches across runs,
and reports grand means plus each estimable effect's alias chain, regularized
Hotelling joint verdict, carriers and per-figure bootstrap intervals at run or
chapter granularity ([designed experiments](../../../../docs/reference/cli.md#designed-experiments-puck-measure-experiment)).

Choose a metric that tracks the change. `bench frames`' boot window is fixed in
ticks, so a change that makes a tick cheaper finishes it in fewer frames, and
its one-off boot hitches then weigh more in `boot.frames.avg` and `p99`: a
per-tick cost change is decided on the tick and simulate percentiles of the
same `host.frames` rows (or a headless `bench world` idle tick), never on boot
frame averages. A request freezes builds the harness can still boot: a frozen
build older than the harness's readiness probe can satisfy is refused before
any sample, so file a pair that both pass a plain `bench frames` first. Under
Git Bash, export `MSYS_NO_PATHCONV=1` before `--metric /...`, or MSYS rewrites
the pointer into a Windows path and the request is refused.

A queued World build can outlive a cancelled start. Do not change a checkout's
sources until its build has finished. The artifact resolver checks the source
key after build admission and after compilation, and discards a build if either
check changed; a capture run must still confirm its implementation through live
counters before accepting measurements.

Retain each prepared `WorldArtifact` lease until its last comparison leg exits.
Stopping a preparation World releases that lease, and other lanes' normal cache
retention can evict the build while a GPU batch queues. Keep builds outside the
GPU hold, and give capture tours a separate bounded leg when frame-budget
sampling and timing would consume their deadline. Preflight console recipes
after integration: memory compaction is `host.memory collect`; renderer-only
probe help is absent in a headless World.
