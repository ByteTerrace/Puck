---
name: agents
description: >-
  Use when handing coding work to another agent, taking over a relay, or
  operating runs through puck agents or the Operator's puck_agent_* tools.
  World agents belong to puck-world.
---

# Passing coding work by relay

A different model brings fresh judgment to the same goal. A relay puts that
judgment and the means to act on it in the same hands. The next agent owns
the worktree, fixes what it judges wrong, verifies the result and carries the
work forward. Sending findings back for someone else to fix splits those
decisions and can turn small differences of taste into repeated exchanges.

## What reaches the next leg

The baton is the next run's first prompt. It comes from the shared run store
and Git. The next CLI starts a fresh session on the same branch, with the
tree as the previous leg left it, including uncommitted edits.

| Part | What it carries | What makes it useful |
|---|---|---|
| Goal | The first leg's first prompt, unchanged across legs | The observable outcome, scope, constraints and checks that distinguish done from unfinished. A brief that names the failing case and the result expected gives every leg the same stopping point. |
| Hand-off | The previous leg's latest message, run id, CLI and state | What changed and why, evidence for decisions, commands run and their results, what remains open or unverified, and any local edits the commits miss. This is where the reason for a surprising choice survives. |
| Commits | Subjects and short hashes from the first leg's starting commit to `HEAD`, oldest first | A map into the actual changes. `git show <hash>` gives the detail behind a decision. The range spans the relay even when the hand-off covers only one leg. |
| Note | Optional text supplied with this hand-off | A new observation, a narrowed question or a constraint that matters on this leg. A note travels one hop. A later `send` also leaves the original goal unchanged. |

For example, a goal of “make waits scriptable” leaves room for conflicting
interpretations. “A caller waiting with `--json` can parse stdout as one status
object and sees progress on stderr during a long turn” gives a leg a concrete
test. A useful hand-off could say “Moved progress to stderr because the JSON
reader failed after 30 seconds. Verified `wait` with a 40-second fixture.
`relay --wait` still needs the same check across the hand-off.”

## Following a relay

`puck agents probe --json` reports installed CLIs, sign-in, models and quota
where available, host load, leases and active runs. The local Operator's
`puck_agents` also includes brief statuses in `runs.all`. Neither chooses a
model or effort. The CLI and Operator share `.claude/agents/<id>/` under the
main checkout across sessions and worktrees.

| In `puck agents` | Operator | Effect |
|---|---|---|
| `start --cli <cli> --new-worktree <branch> --name <id> --brief <file>` | `puck_agent_start` | Opens the first session with the goal. An existing directory works with `--worktree`. |
| `relay <id> --cli <cli> [--name <next>] [--prompt <note>]` | `puck_agent_relay` | Records one successor and returns the source status. `--brief` can supply the note. |
| `status <id> --json` | `puck_agent_status` | Shows the latest turn, message, activity, commits, local changes, log paths and relay. |
| `wait <id> [--seconds <n>]` | `puck_agent_wait` | Follows the named run's latest turn. A bounded wait can return `running`. |
| `send <id> --brief <file>` | `puck_agent_send` | Continues the same CLI session after its turn ends. Resuming an earlier leg can put two writers in the same tree. |
| `stop <id>` | `puck_agent_stop` | Stops a running turn and keeps the tree and records. |

Start and relay forward arguments after `--` verbatim on each turn of the new
run. MCP takes the same strings in `args` without the separator. The supervisor
delivers the prompt on stdin. `--brief -` reads stdin at the launcher too.

A request during a turn appears as `relay.next` with `waiting: true`. The
supervisor starts the successor after exit or timeout and turn cleanup.
A stopped turn or a launch that never starts leaves the request unfired.
A request made after the turn ends fires immediately. Each source accepts
one request. If the result is uncertain, `status` shows what happened.
`relayOf` points back one leg and `relay.legs` follows the chain forward.
A caller outside the run can use `relay --wait` to wait through the next
leg's first turn. A leg waiting for its own successor would block the hand-off.

## Reading the result

A leg that finds the goal met, sees nothing worth changing and leaves the
work untouched can say so in its hand-off. That is convergence. Full status
reports `relay.converged` when multiple legs have started, no successor is
pending, and the last leg succeeded with exactly zero commits of its own.
The signal counts commits between leg baselines, ending at `HEAD`. A missing
count cannot establish convergence. The message, `uncommittedFiles` and
verification results distinguish a genuine finish from a blocked or dirty
turn that happened to report success.

| Hazard | Evidence the relay gives the next owner |
|---|---|
| Spending a leg on taste | The original acceptance checks and the diff show whether a change fixes an observable shortfall. An equivalent spelling needs no commit to justify a leg. |
| Undoing each other's work | The hand-off explains the decision. Earlier run ids lead to messages, event logs and the commits behind it. Reproducing the earlier failure before reversing a fix protects the case that motivated it. |
| A goal too vague to converge | The first prompt exposes the missing criterion. A note can carry a clarified example, and the hand-off can preserve the agreed interpretation and any remaining uncertainty. Without a way to tell, a quiet turn alone proves little. |

## Turn and host hazards

- `running` can mean a launch in progress. A heartbeat every 30 seconds stays
  fresh for 90 seconds even inside a sandbox that hides the PID. With no end
  record and no live process, fresh heartbeat or launch grace, the turn is
  `lost`. `files.supervisor` and `files.stderr` help explain a missing leg.
- `succeeded` needs a successful CLI end event and an exit. A missing or
  unsuccessful event on exit, or a failed launch, reads `failed`. Explicit
  `stopped` and `timed-out` ends take precedence. A CLI still alive 60 seconds
  after its end event is ended with its tree. Foreground verification keeps
  background work from disappearing at turn cleanup.
- Windows turn jobs allow explicit breakaway for nested supervisors. An outer
  sandbox can still prevent detachment (`detached: false`). An Operator outside
  that sandbox can launch runs, or `--wait` keeps the caller alive. CLI turn
  waits print progress on stderr every 30 seconds.
- Linked worktrees can need write access to the main checkout's common `.git`,
  `.claude/agents` and `.claude/leases`. Runs acquire no build or GPU lease for
  their work. A brief can capture the machine's permission and lease constraints.

## References and routing

[CLI reference](../../../docs/reference/cli.md#puck-agentscoding-agent-clis-and-runs) ·
[Operator tools](../../../src/Puck.Mcp/README.md#coding-agents) ·
[Run implementation](../../../src/Puck.Cli.Agents/README.md) ·
[Machine setup](../../../docs/contributing.md#coding-agent-clis)

| Skill | Use when the task involves |
|---|---|
| [tooling](../tooling/SKILL.md) | CLI wiring, checkout setup, host admission and leases. |
| [world-operator](../world-operator/SKILL.md) | Running and inspecting Worlds via MCP or CLI. |
| [puck-world](../puck-world/SKILL.md) | World runtime code, including World agents. |
