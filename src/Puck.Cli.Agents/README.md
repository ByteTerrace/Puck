# Puck.Cli.Agents

`AgentsCommand` (`puck agents`) and the local Operator's `puck_agent_*` tools
share `AgentRuns`. Every worktree reads the main checkout's
`.claude/agents/<id>/` through `AgentRunStore`. A run's state is only what its
records say and its processes show, so any process reads and drives any run.

## Where each responsibility lives

| Type | Responsibility |
|---|---|
| `AgentRuns` | The operations: start, send, stop, wait, status, list, relay, stats and prune. A facade over the parts below. |
| `AgentRunStore` | The store's layout and its records (`AgentRecords.cs`), each with one writer and published whole. |
| `AgentTurns` | A turn's state, error and reading from its records and processes, on the one injected `TimeProvider`. |
| `AgentEventStream` | Folding a turn's event stream from a byte offset, complete lines only, and the tail of a log. |
| `AgentStatuses` | A status from the store alone, as `list` prints it; a full one with Git, the relay and log paths. |
| `AgentRunBrief` | A run's line in a probe, and the receipt of an operation on it: the hand-off after it and what to call next. |
| `AgentRelays` | Relay requests, firing and holding them, plan legs, the chain of legs and the baton. |
| `AgentStatistics` | `stats`: each run's figures, and the same summed by CLI, model and effort. |
| `AgentPruning` | Age and liveness checks for whole relay chains, then deletion under the store's exclusive lock. |
| `AgentChanges`, `AgentGit` | What Git says of a worktree; a commit range's change is computed once and kept. |
| `AgentRelayWait` | Follows the chain from any leg with `DirectoryChangeSignal`, the turn liveness clock and a deadline for a missing successor. |
| `AgentLauncher`, `AgentSupervisor` | Starting a turn's detached supervisor (through `DetachedProcess` in `Puck.Cli.Core`), and running the turn to its end. |
| `AgentCli` | Each CLI's arguments, prompt input, event fold, token count, sign-in and model listing. |
| `AgentDefaults` | `.agents/puck-agents.json` and resolving a family to the newest listed model. |
| `AgentProbe` | `probe`: the CLIs, the machine, and the runs going and lately ended (`AgentRuns.Overview`). |
| `AgentPage` | One page of a listing, newest first; the next is asked for by the id of its oldest entry. |
| `AgentJson`, `AgentText` | The JSON contract and its schemas; the text a reader scans. |

## The contract

Run states (`AgentRunState`), end reasons (`AgentEndReason`) and hold reasons
(`AgentHoldReason`) are strict enums that cross the wire by name. Statuses
(`AgentStatus`), receipts (`AgentRunBrief`), probe reports (`AgentProbeReport`),
stats (`AgentStatsAnswer`) and prune reports are records written by
source-generated JSON (`AgentContractContext`). The Operator's output schemas are
exported from the same metadata (`AgentJson.StatusSchema`, `ReceiptSchema`,
`ProbeSchema`, `StatsSchema`) and
handed to the adapter with its operations, so a tool's advertised schema and its
answers come from one definition. `AgentContractLawTests` validates every kind
of answer against its schema. No default answer grows with the store: a probe lists the running runs and a page
of the rest, stats answer their groups, and the runs behind either come a page at
a time (`AgentReplyBudgetLawTests`). The store's own records use a separate context
(`AgentStoreContext`) that leaves nulls out and requires every constructor
argument without a default. A run record must name its own directory.

The store writes `.claude/agents/format` (`AgentStoreFormatRecord`) and stamps
`format` (`AgentRunStore.Format`) and `writer` (`AgentStoreWriter`) on the run
record (`AgentRunRecord`) and turn claim (`AgentTurnRecord`), without ever
downgrading a newer store stamp. Format 1 turns (inline supervisor in the turn
claim, legacy heartbeat file, and event stream write time) and unversioned
format-2 turns remain readable; any record or store carrying a newer or
unrecognized format refuses with `AgentStoreFormatException`, naming the
writer's checkout and revision so liveness and quiet time are never misread.

## Reading a turn

The turn's claim (`turn-<n>.json`) is the first record its launcher writes, with
the time on the launcher's clock, so a launch under way is judged from the
claim and not from a file time. The supervisor folds each event line into the
turn's summary (`AgentTurnSummary`) as it arrives and republishes it at most
every 5 seconds while events arrive and every 30 seconds regardless; the summary
is the heartbeat, the reading so far, the byte offset it covers and when the
latest line arrived. A reader folds only the lines after that offset, so a
status, a list line or a wait's progress costs the same at a turn's twentieth
hour as at its first minute. The final summary is published before the end
record. Quiet time and liveness are measured on the caller's `TimeProvider`
from the records for format 2; legacy format-1 turns fall back to
`turn-<n>.heartbeat` and `turn-<n>.events.jsonl` write time.

A turn with no end record is running while its summary is younger than
`AgentRuns.HeartbeatFresh`, its supervisor or agent process lives, or its launch
is within `AgentRuns.LaunchGrace`. On Windows an open supervisor log writer
also shows liveness across a sandbox even if publication fails. A turn with
none of these signals is lost. An ended turn is what
its end record says. `exited` requires both exit zero and the CLI's own successful
end-of-turn event. A provider refusal in failure events or the stderr tail reads `exhausted`.
Claude's zero-turn task notifications cannot start the shutdown timer.

## Passing the work

`send` writes a numbered message during a turn. `AgentInput` acknowledges Claude replay UUIDs and Codex steer replies. `AgentRuns.CompleteAsync` takes undelivered messages, including Antigravity's sequential input, into a new turn before settlement; a send after a stopped or failed turn opens with the messages it never took. `AgentMission.Compose` gives a new session every part of the mission and a continued one the message and only the parts its earlier inputs and accepted messages lack. A send after a stop restores the plan. A missing worktree refuses continuation
before a new turn can mask the last recorded end. `relay` gives a new session the same
worktree and branch. `AgentRelays` records one successor in `.claude/agents/<id>/relay.json` and
fires it once the turn has ended, or holds it with an `AgentHoldReason` in
`.claude/agents/<id>/relay.held.json`, so every queued request ends fired or held. A request made
after the turn ended fires regardless of outcome. Otherwise `AgentSupervisor`
settles it (`AgentRuns.SettleAsync`) after the turn's job is disposed; `stop` and a launch whose
supervisor never starts settle it in the supervisor's place, and a fresh request
settles one no supervisor reached. A failed, timed-out, stopped or lost turn
holds even after a commit. An exhausted turn passes unfinished work to a
different CLI and holds for the same one. A next leg refused before it is created
holds as `not-started`. A replacement for a held request archives the earlier
pair as `relay.<n>.json` and `relay.<n>.held.json`.
The first leg's `relay.lock` serializes launches, continuations, stops and
hand-offs for the chain. A `send` that sees an end before the supervisor
settles it keeps the changes and settles the request itself before claiming
another turn. Only an idle chain admits a continuation. A running earlier
leg also prevents a hand-off from the tail. The lock is released after
launch, so status and other relays can proceed during the turn.
A successor must point back to its source. If another run takes
the queued name first, the request holds as `not-started` and can be retried.

The baton is the next run's first prompt: the leg's number and run id, the
relay's protocol, the chain's current goal and constraints, the previous leg's message
and state, the commits since the first leg's base, what the next CLI's
environment needs (`AgentCli.BatonHint`) and an optional note. A plan
(`AgentRelayRequest.Then`, `Cycle`, `MaxLegs`) writes each leg's own request
for the following `AgentLegSpec` before the leg starts. Only a successful leg reporting `PUCK converged` with current evidence for every id ends a plan as `converged`.
`AgentMission` reads the checkout's working terms at each delivery. `AgentChecks` rejects a dirty hand-off and checks committed changes through `puck gate --fast`, except where they lie in `experimental/vNext` alone, whose laws the leg runs itself. Failed checks return their tail to the session for up to three attempts in total. Full status shows the ordered
`relay.legs` with per-leg commit counts, any pending `relay.next`, the hold and
`relay.converged`.

## Stats and pruning

`AgentStatistics` reads each turn once, adding Claude Code's per-turn usage
or taking Codex's or Antigravity's latest session totals. Each CLI's
`AgentCli` reads a usage report into `AgentTokens`: fresh input, cache
writes, cache reads and output; every CLI's `output_tokens` already
includes reasoning. A class the stream does not report, such as
Antigravity's cache writes, is null. Status folds the same counts through
`AgentTurns.Tokens`. A group sums each class over the runs that report it
and counts the runs that reported no usage. It visits runs in start order
per worktree and tracks the latest end for overlap and a queue of ends for
succession. A lost turn counts through its last heartbeat or, without one,
its launch. The report asks
`AgentChanges` for each run's commits and lines; a range between two commits is
read from Git once and kept in `.claude/agents/<id>/own-change.json`.
The leg owns non-merge commits on the first-parent path, excluding jumps
that its HEAD reflog records as fast-forwards. Lines are the net additions
and deletions in each stretch between imports. The store ignores older
figures that included merged history.
`AgentRuns.SettleAsync`, which follows every recorded end (the supervisor's,
`stop`'s and a failed launch's), keeps the range to the turn's `endCommit` while
the worktree and branch still answer, so removing either, or collecting the
commits, erases nothing. A range not yet kept whose worktree is gone is counted
from its two recorded commits in the shared repository. Only the original
worktree can supply a moving `HEAD`. `AgentRuns.Prune`
selects only chains whose runs have all ended at least as long ago as the
caller asks. Launches, sends, stops and relay hand-offs share a hold on
`.prune.lock`. Deletion takes it exclusively before reading the store or
reports it busy. A dry run takes no lock. A turn holds no lock while its CLI
works. Its supervisor takes a shared hold from publication of the end record
through settlement of its relay.

## Turn lifetime

Codex protects the resolved Git directory of a linked worktree independently
of the common directory. On first and resumed turns, `AgentGit` checks that
Git names a direct child of the main checkout's `.git/worktrees` and that
its `gitdir` points back to this worktree. `AgentCli` layers just that key
into `permissions.puck.filesystem`. The [machine configuration](../../docs/contributing.md#coding-agent-clis)
provides the common directory. All three CLIs run the tracked commit hook.

`AgentLauncher` starts the supervisor from the caller's immutable CLI and
waits for it to pin that build and open its turn log. The supervisor keeps
its own pin for the turn. A create-only ownership record arbitrates a slow launch against its timeout. Each Windows supervisor joins a lifetime job before spawning the CLI. The inner turn job denies breakaway and closes before verification. Linux uses a separate process group when setsid is installed. Nested runs report the parent run when its CLI can be identified by PID and start time. The supervisor waits at 90% observed commit charge before starting the CLI. An end-of-turn event ends the turn only once no live correction is in flight (`AgentInput.InFlight`); a replayed message after Claude's result reopens the turn until its next result. A CLI still running 60 seconds after that is
ended with its tree. Turns have no time limit by default; an explicit
`--timeout-minutes` records `timed-out` if it wins. The supervisor watches
both deadlines while it delivers the prompt, even if the CLI never reads stdin.
On each five-second publication check the supervisor also reads the end
record. It stops the CLI itself if a caller recorded a stop but could not
reach the processes. A stopped turn with a live agent, supervisor or Windows
log writer prevents another writer in that chain and keeps it from pruning.

## Documentation

- [CLI reference](../../docs/reference/cli.md#puck-agentscoding-agent-clis-and-runs)
- [Relay skill](../../.claude/skills/agents/SKILL.md)
- [Operator tools](../Puck.Mcp/README.md#coding-agents)
- [Puck.Cli](../Puck.Cli/README.md)
