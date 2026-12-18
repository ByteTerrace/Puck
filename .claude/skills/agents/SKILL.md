---
name: agents
description: >-
  Use when leading coding agents or taking over as lead, handing work to
  another agent, taking over a relay, or operating runs through puck agents or
  the Operator's puck_agent_* tools. World agents belong to puck-world.
---

# Passing coding work by relay

## Leading, or taking over as lead

Where a machine has a lead plan, it is `plan.md` in the `lead` folder of the
main checkout's `.claude`, untracked because it describes that machine: what is
running, what is queued, what the owner decided, and how to pick up after a
restart. Read it first, compare it with `puck agents probe`, `puck lease status` and
`git worktree list`, and keep it current. Runs, their trees and their hand-offs
outlive a session. After a reboot a running leg reads `lost`: `send` resumes
its session, and a fresh `relay` continues from its tree.

The lead chooses how to split and staff the work. What has paid off here is
measuring a problem before briefing it, reading the work early and often
rather than its status, and trying a result in the states people meet (clean,
edited, broken and new worktrees) before landing it.

A different model brings fresh judgment to the same goal. A relay puts that
judgment and the means to act on it in the same hands. The next agent owns
the worktree, fixes what it judges wrong, verifies the result and carries the
work forward. Sending findings back for someone else to fix splits those
decisions and can turn small differences of taste into repeated exchanges.

## What reaches the next leg

The baton is the next run's first prompt. It comes from the shared run store
and Git. The next CLI starts a fresh session on the same branch, with the
tree as the previous leg left it, including uncommitted edits. The baton
opens with the leg's number and its own run id, so the leg can read its own
status.

| Part | What it carries | What makes it useful |
|---|---|---|
| Goal | The first leg's first prompt, unchanged across legs | The observable outcome, scope, constraints and checks that distinguish done from unfinished. A brief that names the failing case and the result expected gives every leg the same stopping point. |
| Hand-off | The previous leg's latest message, run id, CLI and state | What changed and why, evidence for decisions, commands run and their results, what remains open or unverified, and any local edits the commits miss. This is where the reason for a surprising choice survives. |
| Commits | Subjects and short hashes from the first leg's starting commit to `HEAD`, oldest first | A map into the actual changes. `git show <hash>` gives the detail behind a decision. The range spans the relay even when the hand-off covers only one leg. |
| Environment | For Codex and Antigravity, what the CLI's sandbox needs to take work over | The commands that must run outside the sandbox or in the foreground, and the Operator tools that reach other runs. |
| Note | Optional text given to `relay` | A new observation, a narrowed question or a constraint for the next leg and every leg of its plan. A later `send` leaves the goal unchanged. |

For example, a goal of “make waits scriptable” leaves room for conflicting
interpretations. “A caller waiting with `--json` can parse stdout as one status
object and sees progress on stderr during a long turn” gives a leg a concrete
test. A useful hand-off could say “Moved progress to stderr because the JSON
reader failed after 30 seconds. Verified `wait` with a 40-second fixture.
`relay --wait` still needs the same check across the hand-off.”

## Following a relay

Run `puck` on PATH in the leg's worktree. It follows the worktree's sources
across edits and hand-offs. Leave CLI builds and copies out of briefs.
A read-only session reuses the same tools build. On a miss, run
`puck --version` in the same tree from a writable session. Engine commands
use a separate build that `puck generate --check` can prepare.

The CLI and Operator share `.claude/agents/<id>/` under the main checkout
across sessions and worktrees.

From outside the relay, Claude Code, Codex and Antigravity can all run
`puck agents wait <id> --relay --json` once in a shell for any leg id.
Claude Code can also background a long `puck_wait` call in an interactive
session. Its event subscriptions require an interactive session and are
unavailable to the relay's `--print` turns. In Codex and Antigravity, use
`puck_wait` with `relay` set to the id for a wait that outlives the call.
If any client gets `pending`, run `puck mcp wait "<record>"` once with the
returned path or resume by `operationId`. The answer gives the chain and
reason. Exit 0 means success, convergence or max-legs, 1 needs attention,
2 means no relay, and 3 means a bounded wait expired. Repeating is safe.

| In `puck agents` | Operator | Effect |
|---|---|---|
| `probe [--models] [--before <id>] --json` | `puck_agents` | Installed CLIs, resolved repository defaults, sign-in, host load, leases, every running run and the newest of the rest. `models` adds each CLI's models. Pass `runs.before` as `before` for older ended runs alone in `runs.recent`. |
| `start --cli <cli> --new-worktree <branch> --name <id> --brief <file>` | `puck_agent_start` | Opens the first session with the goal and answers a receipt. An existing directory works with `--worktree`. |
| `relay <id> --cli <cli> [--name <next>] [--prompt <note>]` | `puck_agent_relay` | Records one successor and answers the source run's receipt. `--brief` can supply the note. |
| `relay <id> ... --then <cli[:model[:effort]]>... [--cycle --max-legs <n>]` | `then`, `cycle`, `maxLegs` | Records a plan whose later legs fire without a caller. |
| `status <id> --json` | `puck_agent_status` | Shows the latest turn, message, activity, commits, local changes, log paths and relay. |
| `wait <id> [--seconds <n>]` | `puck_agent_wait` | Follows the named run's latest turn. A bounded wait can return `running`. |
| `wait <id> --relay` | `puck_wait` with `relay` | Follows every hand-off. A lost leg or a successor overdue by two minutes ends the wait even when the request is still queued. |
| `send <id> --brief <file>` | `puck_agent_send` | Continues the same CLI session once the turn ends and its relay is idle. |
| `stop <id>` | `puck_agent_stop` | Stops a running turn and keeps the tree and records. |
| `stats [--runs [--before <id>]] --json` | `puck_agent_stats` | What this repository's runs did by CLI, model and effort, or with `runs` a page of the runs themselves. |
| `prune --days <n> [--dry-run]` | — | Removes ended runs older than `<n>` days, relays whole, never a running run. |

A receipt gives the run's id, state and worktree, the hand-off after it and, in
`next`, what to call next. `status` holds the detail. An Operator error that
begins `Refused:` or `Invalid argument:` started and changed no run; after any other,
look at the run before retrying.

Repository defaults live in `.agents/puck-agents.json` at each checkout's
root, naming each CLI's model family and effort. Unset `--model` or `--effort`
values resolve that file's entry at launch (each family resolved to the newest
model of it the CLI lists), falling back to the CLI's own configured default
when no entry applies; an explicit `--model` or `--effort` overrides. `probe`
shows how each CLI's default resolves now, and nothing else picks. `stats`
reports how runs here ended under each, their time and tokens, what they
committed, what the run after them changed and how many relay legs converged.
Tokens come as fresh input, cache writes, cache reads and output, which
already includes reasoning; a class the CLI does not report is null, never 0.
Runs that shared a worktree at once are left out of change totals. A turn's
end keeps what the run committed through it, so removing the worktree or
deleting its branch erases nothing. A missing worktree cannot supply `HEAD`
or accept another turn.
Stats estimate a lost turn's end from its last heartbeat or its launch.

Pruning selects a relay only if every leg qualifies. If a launch, stop,
hand-off or another prune is in progress, deletion can report the store busy.
Retry after the operation finishes. A dry run reads a snapshot without locking.

Turns have no time limit by default. An explicit limit covers prompt delivery
even if the CLI never reads stdin. A long quiet can mean a stuck agent or
a slow build. `quietMinutes` in full and brief status measures the time since
the running turn's latest event, as its supervisor recorded it. The heartbeat
only says the supervisor lives.
The caller can compare activity and logs with the work in progress before
deciding whether to stop it. A bounded wait leaves the turn alone. Stopping
a leg holds its queued relay as `stopped`, so a fresh `relay` can pass the
work on. If the caller cannot reach the processes, the supervisor checks
for the stop every five seconds. A refusal saying the leg is still stopping
means cleanup is in progress. Retry after the processes exit.

For large work, Codex's `gpt-6.3-astra` offers `--effort persistent` as an
explicit choice. It costs more tokens and can spend up to 24 hours in one
turn, improving and verifying the result and sleeping between checks. It can
also take on follow-up work beyond the goal. A clear scope and stopping
point in the goal matter here. Leave the turn unlimited or allow at least
1,440 minutes with `--timeout-minutes`. A plan shares that limit across its
legs, each with its own clock.

Start and relay forward arguments after `--` verbatim on each turn of the new
run. MCP takes the same strings in `args` without the separator. The supervisor
delivers the prompt on stdin. `--brief -` reads stdin at the launcher too.

A request during a turn appears as `relay.next` with `waiting: true`. The
supervisor decides whether to start the successor after turn cleanup.
Once the turn has ended, a request fires or holds with a reason. A stop
holds it at once. A lost leg's request reads waiting until a fresh `relay`
settles it and takes its place.
A request made after the turn ends fires immediately regardless of outcome.
Each source has at most one successor. A `send` that reaches the end before
the supervisor settles the queued request does so itself. If the hand-off
starts a new leg, wait for the relay to finish before resuming an earlier
session. A resumed earlier leg's receipt points to its own turn wait. A
relay wait still reads the last leg. Separate runs started in the same
directory can still overlap.
If the result is uncertain, `status`
shows what happened.
`relayOf` points back one leg and `relay.legs` follows the chain forward.
A caller outside the run can use `relay --wait` to wait through the next
leg's first turn. A leg waiting for its own successor would block the hand-off.

A successful turn passes the work to the requested successor. In a plan,
advancing to a later leg also requires a commit. A failed, timed-out,
stopped or lost turn holds a queued relay even if it committed. A provider refusal can
leave a leg `exhausted`. Its unfinished work passes to the next CLI even
without a commit if that CLI differs. The baton flags the interruption.
The same CLI would use the same account, so the relay holds instead.

`--cycle` repeats the plan until a hold and requires `--max-legs`,
which counts the first leg. Every plan leg gets the note and timeout.
Arguments after `--` reach only the next leg. `relay.next` shows the
remaining plan and `onlyIfChanged`.

## Reading the result

A leg that finds the goal met, sees nothing worth changing and leaves the
work untouched can say so in its hand-off. That is convergence. Full status
reports `relay.converged` when multiple legs have started, no successor is
pending, and the last leg succeeded with exactly zero commits of its own.
Stats and plan decisions count first-parent commits, skipping merges and
fast-forwards identified by the worktree's HEAD reflog. A base merge alone
can converge. Each count ends at the leg's recorded `endCommit`, falling back to the next
leg's base or `HEAD` for the last leg. A missing count cannot establish
convergence. The message, `uncommittedFiles` and
verification results distinguish a genuine finish from a blocked or dirty
turn that happened to report success.

`relay.held` distinguishes `converged` from `failed`, `timed-out`,
`exhausted`, `stopped` and `lost`. `unknown-commits` means Git could not
establish whether the leg made a commit. `max-legs` means the bound was
reached. `not-started` means the next leg was refused before it existed,
for example because its worktree is gone or an unrelated run took its name
while it waited. A fresh `relay`
request can replace a held request, for example with a clarified note.
The store keeps the previous request and reason in numbered files.
A pending request or an existing successor rules out another relay.

| Hazard | Evidence the relay gives the next owner |
|---|---|
| Spending a leg on taste | The original acceptance checks and the diff show whether a change fixes an observable shortfall. An equivalent spelling needs no commit to justify a leg. Each such commit keeps a plan running. |
| Undoing each other's work | The hand-off explains the decision. Earlier run ids lead to messages, event logs and the commits behind it. Reproducing the earlier failure before reversing a fix protects the case that motivated it. A plan whose legs keep reversing each other commits every leg until `max-legs`. Per-leg commit counts and the commit subjects show the churn. |
| A goal too vague to converge | The first prompt exposes the missing criterion. A note can carry a clarified example, and the hand-off can preserve the agreed interpretation and any remaining uncertainty. Without a way to tell, a quiet turn alone proves little. |
| Work left uncommitted | A plan reads only commits. A leg that edits without committing and succeeds ends the plan as `converged`. `uncommittedFiles` and the hand-off show the difference. |

## Turn and host hazards

- `running` can mean a launch in progress. The supervisor's summary, rewritten
  at least every 30 seconds, stays fresh for 90 seconds even inside a sandbox
  that hides the PID. On Windows a supervisor that still holds its log open
  for writing also shows the turn is live. With no end record and no sign of
  life or launch in progress, the turn is `lost`. `files.supervisor` and `files.stderr` help
  explain a missing leg.
- `succeeded` needs a successful CLI end event and an exit. A failed exit
  with evidence of a provider refusal in failure events or stderr reads
  `exhausted`. Other unsuccessful exits and failed launches read `failed`. Explicit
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
- Every worktree shares one stash, and uncommitted work cannot be recovered, so
  the deny rules in `.claude/settings.json` and Codex's `.codex/rules/git.rules`
  refuse `git stash drop`, `pop` and `clear`, hard resets, `git clean`,
  `git checkout -- <paths>` and merging pull requests. Set work aside with a WIP
  commit instead.
- The run store stamps `format` and `writer` in `run.json`, `turn-<n>.json` and
  `.claude/agents/format`. Format-1 and format-2 runs both read accurately, while
  any newer or unrecognized format refuses with the writer's checkout and
  revision instead of misjudging liveness or quiet time.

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
