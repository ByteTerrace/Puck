# Timing requests

How the lead files and runs a timing question a lane's hand-back names.
[The skill](../SKILL.md#readings-and-measurement) routes here.

A lane names a timing question in its hand-back, and the lead files it with
`puck measure request`: frozen before and after
World artifacts, given explicit `--before-input-tree` and `--after-input-tree`
roots (or commits, which freeze their whole trees), the bench world, startup,
frames or sweep command, numeric JSON-pointer metrics and `--decides`. `puck
measure list` shows the queue; the lead's `puck measure run` takes quiet once
and drains it with ABAB pairs, reporting median, IQR and paired differences
from those existing measurement harnesses. `bench frames` reads windowed boot
history or selected sweep-tour stops through the existing World launch and
control session; select GPU passes explicitly with `--gpu-pass` and use the
exact `world.gpu-timing` node and pass names. Its full-window check reads the
required sample count from that console answer, and every stop rearms timing so
the previous view cannot supply its samples. Filing uses the same stop and pass
selection as execution and refuses unsupported pointers before freezing. See the
[measurement reference](../../../../docs/reference/cli.md#puck-measurequeued-measurement-windows).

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
