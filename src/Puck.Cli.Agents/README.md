# Puck.Cli.Agents

`AgentsCommand` and the local Operator's `puck_agent_*` tools share `AgentRuns`.
Every worktree reads the main checkout's `.claude/agents/<id>/` through
`AgentRunStore`. `AgentProbe` reports installed CLIs, models, sign-in, quota,
machine load and running turns. `AgentCli` builds each CLI's arguments and
reads its event stream. The prompt travels on standard input. On `start` and
`relay`, arguments after `--` reach the new run verbatim on every turn.

## Passing the work

`send` continues an ended session. `relay` gives a new session the same
worktree and branch. `AgentRuns.RelayAsync` records one successor in
`.claude/agents/<id>/relay.json` and returns the source run's status. It calls `FireRelayAsync`
immediately if the turn has ended. Otherwise `AgentSupervisor` fires the
request after an exit or timeout and disposal of the turn job. A stop or
failure to start leaves a queued request unfired.

The next run's prompt is the baton. It carries the original goal, the last
leg's final message and state, commits since the first leg's base and an
optional note. `relayOf` links back one run. Full status shows the ordered
`relay.legs`, per-leg commit counts and any pending `relay.next`.
`relay.converged` requires multiple legs, no pending successor and a
successful final leg with zero commits. The worktree can still be dirty.

## Turn lifetime

`AgentLauncher` starts a supervisor from a private CLI copy under
`.claude/agents/.cli/`. On Windows the turn job ends its remaining members
when closed but allows explicit breakaway, so another supervisor can
outlive the turn when enclosing jobs permit it. `DetachedProcess` reports
`detached: false` if the launcher must stay in the caller's job.

The supervisor beats every 30 seconds. A heartbeat younger than 90 seconds
keeps a turn with no end record running even where its PID is invisible.
A CLI still running 60 seconds after its end event is ended with its tree.
The event determines success on exit. A separate `--timeout-minutes` limit
records `timed-out` if it wins. During turn waits, `wait` and `--wait` print
progress to standard error every 30 seconds, leaving stdout for the result.

## Documentation

- [CLI reference](../../docs/reference/cli.md#puck-agentscoding-agent-clis-and-runs)
- [Relay skill](../../.claude/skills/agents/SKILL.md)
- [Operator tools](../Puck.Mcp/README.md#coding-agents)
- [Puck.Cli](../Puck.Cli/README.md)
