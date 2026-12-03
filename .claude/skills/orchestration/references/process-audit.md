# Audit the process before the owner does

[The skill](../SKILL.md) routes here.

The lead's job is throughput of landed, correct code; a process defect the owner has to point out is
a lead failure. Measure what the owner cares about, not machine load alone:

- time from a lane's last commit to its landing on the integration branch;
- lane slots not implementing right now;
- each family's implementation and review turns in the current wave (a reading, not a quota);
- the board's age against the newest lane change;
- merges since the last bulk window. Past ten, the window is the next thing the lead does: no new
  brief goes out until it has run. One session merged about fifteen lanes with no window and
  nothing booted, while the hole in the gallery's ground waited for the owner to find;
- findings not yet routed: every review findings file and every hand-back **Found** and **Needs
  you** line has an owner, a lane, a packet entry or a reason. One session left four of a review's
  six high findings unowned for hours because the file was read but never routed;
- environment faults reported by any lane or hook (a broken shell, a provenance mismatch, a stale
  skill copy, a tool refusing). The lead fixes or routes them within the hour, because every lane
  pays for them. One session ran hours with Bash broken for every lane, and dispatched lanes against
  a skills mismatch the start-up check had already reported.

At a session's start, before the first brief: `puck agents provenance` is clean; Bash and PowerShell
both run a trivial command; local patches to third-party tools that
[upstream bugs](../../../../docs/upstream/README.md) lists are still in place; no World or worktree
is left over from an earlier session.

Read lane state with `puck lanes` ([reference](../../../../docs/reference/cli.md#puck-lanesone-line-per-worktree)),
never an ad hoc scan of the worktrees: one line per worktree with its commits ahead, changed files,
last commit, newest write, log exit, lease state and a `STALL` mark. Run `puck lanes --watch 0`
(until cancelled; a timed watch ends and misses later finishes) as the one background monitor: it
prints only a lane finishing, stalling or resuming, a lease changing, or a lane appearing or leaving.
Re-arm it only after the previous watcher has ended or been stopped (`TaskStop`), and still run
`puck lanes` for `done` rows at every hand-back and before every status report. A findings-only
lane's launch writes `<worktree>/.claude/scratch/<lane>.task` holding `mode: findings-only` and
`report: <its findings path>`, so `puck lanes` judges it by its log and report, and tells a delivered
report (`reported`) from a process that exited without one (`exited`). A review that writes findings
as it goes reads as `reported` before it ends, so act on its file only after its process has exited.

Arm the recurring audit as a background monitor, which reports while the lead is busy; a session
cron fires only when the lead is idle and misses the drift it exists for. On each audit, act on what
degraded in the same turn: a ready lane waiting more than an hour for a batch, an idle slot with
ready work, a lane held for anything but the next batch, a stalled lane, or a stale board.

When an owner correction reveals a process rule, change the skill that drives the behaviour (this
one, `review-passes`, `verification`, `delegate`) in the same turn. Generalize it first (the owner's
ruling): name the behaviour the correction points at, write the principle that prevents the whole
pattern, and keep the incident only as its case. Two narrow rules for one pattern mean the principle
was missed. Write the intent rather than quoting the owner as the rule (AGENTS.md rule 9).
