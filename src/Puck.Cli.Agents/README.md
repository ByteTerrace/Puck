# Puck.Cli.Agents

`AgentsCommand` and the local Operator's `puck_agent_*` tools share `AgentRuns`.
Every worktree reads the main checkout's `.claude/agents/<id>/` through
`AgentRunStore`. `AgentProbe` reports installed CLIs, models, resolved
repository defaults, sign-in, machine load and running turns. `AgentDefaults`
reads `.agents/puck-agents.json` in the run's checkout (stopping at `.git`),
resolves any unset model family to its newest listed model via
`AgentCli.ResolveFamily` when the run starts, and marks `AgentRunRecord.Defaulted`
when a default supplied either value. `AgentCli` builds each CLI's arguments
and reads its event stream. The prompt travels on standard input. On `start`
and `relay`, arguments after `--` reach the new run verbatim on every turn.

## Passing the work

`send` continues an ended session. `relay` gives a new session the same
worktree and branch. `AgentRuns.RelayAsync` records one successor in
`.claude/agents/<id>/relay.json` and returns the source run's status. It calls `FireRelayAsync`
immediately if the turn has ended, regardless of outcome. Otherwise
`AgentSupervisor` evaluates the request once the turn ends and its job is
disposed; `stop` and a launch whose supervisor never starts evaluate it in
the supervisor's place, and a fresh `RelayAsync` settles a request no
supervisor reached. Every queued request ends fired or held. A failed,
timed-out, stopped or lost turn holds it even after a commit. A provider
refusal in the CLI's failure events or stderr on an
unsuccessful exit reads `exhausted`. The baton flags the unfinished work
and passes it to a different CLI even without a commit. A request for the
same CLI holds. A next leg refused before it is created holds the request as
`not-started`.

The next run's prompt is the baton. It names the leg's own run id and carries
the original goal, the last leg's final message and state, commits since the
first leg's base, an optional note, and what the next CLI's environment needs
(`AgentCli.BatonHint`). `relayOf` links back one run. Full status shows the
ordered `relay.legs`, per-leg commit counts and any pending `relay.next`.
Each count ends at the leg's `endCommit` when recorded, falling back to the
next leg's base or the current `HEAD` for the last leg.
`relay.converged` requires multiple legs, no pending successor and a
successful final leg with zero commits. The worktree can still be dirty.

A plan (`AgentRelayRequest.Then`, `Cycle`, `MaxLegs`) continues without a
caller. Before launching a leg's supervisor, `AgentRuns` writes that leg's own
`.claude/agents/<id>/relay.json` for the plan's next `AgentLegSpec`, marked `WhenChanged`. That
relay requires a successful leg to have made a commit. A cycling plan appends
each fired leg to its end. A hold records `AgentRelayHold` in
`.claude/agents/<id>/relay.held.json`. Reasons include `converged`, the leg's
`failed`, `timed-out`, `exhausted`, `stopped` or `lost` state, `unknown-commits`
when Git cannot establish the count, `max-legs`, and `not-started`. A new request can replace a held one.
`AgentRunStore.TryWriteRelay` keeps the earlier pair as `relay.<n>.json` and
`relay.<n>.held.json`. Plan legs carry the note and timeout. Only the next
leg receives forwarded arguments.

## Stats

`AgentRuns.StatsAsync` reads every run for `puck agents stats` and
`puck_agent_stats`. It groups runs by CLI, reported or asked model and effort,
with states, time, each CLI's own token counts, commits and lines, the next
run in the worktree and converged legs. Changes end at the supervisor's
`AgentEndRecord.EndCommit`. Runs whose spans overlap in one worktree are flagged
and left out of change totals. `linesChangedAfter` counts a successor's
changes only when neither run shared its worktree.

## Turn lifetime

`AgentLauncher` starts a supervisor from the same immutable CLI as the
caller. The supervisor pins that build for its own lifetime. On Windows the turn job ends its remaining members
when closed but allows explicit breakaway, so another supervisor can
outlive the turn when enclosing jobs permit it. `DetachedProcess` reports
`detached: false` if the launcher must stay in the caller's job.

The supervisor beats every 30 seconds. A heartbeat younger than 90 seconds
keeps a turn with no end record running even where its PID is invisible.
A CLI still running 60 seconds after its end event is ended with its tree.
The event determines success on exit. Turns have no time limit by default.
An explicit `--timeout-minutes` records `timed-out` if it wins. Full and
brief status report `quietMinutes` since the running turn's last event
stream write, or since launch before the stream exists. The caller decides
whether a long quiet warrants stopping the turn. During turn waits, `wait` and `--wait` print
progress to standard error every 30 seconds, leaving stdout for the result.

## Documentation

- [CLI reference](../../docs/reference/cli.md#puck-agentscoding-agent-clis-and-runs)
- [Relay skill](../../.claude/skills/agents/SKILL.md)
- [Operator tools](../Puck.Mcp/README.md#coding-agents)
- [Puck.Cli](../Puck.Cli/README.md)
