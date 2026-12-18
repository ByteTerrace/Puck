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
| Goal | Current goal and constraints, corrected with `send --goal` or `send --constraints` | The observable outcome, scope, constraints and checks that distinguish done from unfinished. A brief that names the failing case and the result expected gives every leg the same stopping point. |
| Hand-off | The previous leg's latest message, run id, CLI and state | What changed and why, evidence for decisions, commands run and their results, what remains open or unverified, and any local edits the commits miss. This is where the reason for a surprising choice survives. |
| Commits | Subjects and short hashes from the first leg's starting commit to `HEAD`, oldest first | A map into the actual changes. `git show <hash>` gives the detail behind a decision. The range spans the relay even when the hand-off covers only one leg. |
| Environment | Each CLI's environment hint and the checkout's `.agents/working-terms.md` | The commands that must run outside the sandbox or in the foreground, and the Operator tools that reach other runs. |
| Note | Optional text given to `relay` | A new observation, a narrowed question or a constraint for the next leg and every leg of its plan. A plain `send` leaves the goal unchanged. |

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
reason. Exit 0 means an ordinary successful end. Failure returns 1, no relay 2, a pending wait 3, convergence 4, max-legs 5, a stop 6 and checks-failed 7. Repeating is safe.

| In `puck agents` | Operator | Effect |
|---|---|---|
| `probe [--models] [--before <id>] --json` | `puck_agents` | Installed CLIs, resolved repository defaults, sign-in, host load, leases, every running run and the newest of the rest. `models` adds each CLI's models. Pass `runs.before` as `before` for older ended runs alone in `runs.recent`. |
| `start --cli <cli> --new-worktree <branch> --name <id> --brief <file>` | `puck_agent_start` | Opens the first session with the goal and answers a receipt. An existing directory works with `--worktree`. |
| `relay <id> --cli <cli> [--name <next>] [--prompt <note>]` | `puck_agent_relay` | Records one successor and answers the source run's receipt. `--brief` can supply the note. |
| `relay <id> ... --then <cli[:model[:effort]]>... [--cycle --max-legs <n>]` | `then`, `cycle`, `maxLegs` | Records a plan whose later legs fire without a caller. |
| `status <id> --json` | `puck_agent_status` | Shows the latest turn, message, activity, commits, local changes, log paths and relay. |
| `wait <id> [--seconds <n>]` | `puck_agent_wait` | Follows the named run's latest turn. A bounded wait can return `running`. |
| `wait <id> --relay` | `puck_wait` with `relay` | Follows every hand-off. A lost leg or a successor overdue by two minutes ends the wait even when the request is still queued. |
| `send <id> --brief <file>` | `puck_agent_send` | Steers Claude and Codex. Antigravity takes the next turn. After a stop, resumes the session and restores the plan. |
| `stop <id>` | `puck_agent_stop` | Stops a running turn, preserving its tree, records and plan. |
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
delivers the prompt on stdin. Claude acknowledges stream messages with replay UUIDs. Codex uses app-server steering. Antigravity reads sequential prompts. `--brief -` reads stdin at the launcher too.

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

A successful turn advances the plan until explicit convergence or its bound.
An exhausted account can hand off to a different CLI. Other failures hold
the plan. A new relay replaces a held plan. A cycle requires `--max-legs`
and counts the first leg. Only the next leg receives arguments after `--`.

## Reading the result

At start, give each required outcome a stable `--obligation <id>` (default
`goal`). Use `--constraints` for instructions that might change. Each new
session gets the goal, constraints, environment, working terms (read afresh)
and hand-off format. A continued session (a `send`, a live message or a check's
retry) gets the message and only the parts it has not yet received, so a
correction sent with `--goal` or `--constraints` reaches it and later legs.
A plain message leaves both intact. After a stop, `send` restores the held plan,
and messages the stopped or failed turn never took open the next turn. Use the shared run id to reach a
different session. A CLI's native agent list can be limited to its own
session. The Operator and CLI use the same local store.

Begin a hand-off with one line per obligation. For example, use
`PUCK parser passed <full HEAD hash> empty-input law passed` or
`PUCK renderer blocked no adapter`. Other states are `failed` and
`unverified`. A clean revision and complete evidence let the leg declare
`PUCK converged` on a line by itself. Read the actual diff and evidence
before accepting work. Missing or stale rows remain unverified.
Commit counts are descriptive. Repeated edits to the same lines are a
reason to inspect the rationale and clarify the goal.

The supervisor queues starts at 90% observed commit charge. A dirty
hand-off or failed fast gate returns feedback to the same session.
After three attempts, or if there is no session to continue, it reports
`checks-failed`. The gate uses the leg's starting commit and waits for
10 GiB free. Full qualification remains a separate decision.

## Turn and host hazards

- `running` can mean a launch in progress. The supervisor's summary, rewritten
  at least every 30 seconds, stays fresh for 90 seconds even inside a sandbox
  that hides the PID. On Windows a supervisor that still holds its log open
  for writing also shows the turn is live. With no end record and no sign of
  life or launch in progress, the turn is `lost`. `files.supervisor` and `files.stderr` help
  explain a missing leg.
- `succeeded` needs a successful CLI end event, exit zero and applicable checks. A failed exit
  with evidence of a provider refusal in failure events or stderr reads
  `exhausted`. Other unsuccessful exits and failed launches read `failed`. Explicit
  `stopped` and `timed-out` ends take precedence. A correction still in flight
  keeps the turn open: Claude can take one after its result and answer it with
  another. A CLI still alive 60 seconds after its last end event, with nothing
  in flight, is ended with its tree and reads `failed`. Foreground verification keeps
  background work from disappearing at turn cleanup.
- Windows turn jobs keep nested processes in the job. An enclosing job can prevent detachment (`detached: false`). An Operator outside
  that sandbox can launch runs, or `--wait` keeps the caller alive. CLI turn
  waits print progress on stderr every 30 seconds.
- A linked worktree needs the machine's write grant for the common `.git`
  (objects and refs). Codex also protects the directory that the worktree's
  `.git` file names. On each start and resume, `puck agents` adds that exact
  registration to the `puck` profile after checking its link back to this
  worktree. Compare `git rev-parse --absolute-git-dir` with the session's
  writable roots if Git cannot create `index.lock`. A moved tree can keep its
  old registration name. See [machine setup](../../../docs/contributing.md#coding-agent-clis).
- Use ordinary `git add` and `git commit`. The tracked message hook uses native
  Node on Windows and `sh` with `grep` on Linux. Keep verification enabled: the
  push hook refuses a trailer that `--no-verify` let into a commit, and the lead
  then has to rewrite the branch.
  On Windows the low-integrity sandboxes
  deny MSYS shared object creation and WSL access. Send Linux checks to the
  lead on the Steam Machine. Linked agent worktrees cannot push.
- Starting runs also needs the shared `.claude/agents` store. Runs acquire no
  build or GPU lease for their work. Allow writes to the shared `.claude/leases`
  and take the appropriate lease for heavy work.
- Every worktree shares one stash, and uncommitted work cannot be recovered, so
  the deny rules in `.claude/settings.json`, Codex's `.codex/rules/git.rules` and Antigravity's session settings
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
