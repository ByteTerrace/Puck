# Puck.Cli.Agents.Tests

These laws hold `puck agents` where no live agent is needed. Each CLI's event reader turns the streams that CLI wrote on
real turns into one reading: the session (never an empty one), success only from that CLI's own end-of-turn event, the
final message, the usage, an unfinished stream, a failed turn, and a line that is not JSON or is cut short. A fold
resumed from any line reads what a fold of the whole stream reads, and a status reads a turn from its summary and the
lines after it, never what the summary covers. The run store writes each record once, accepts only safe run ids, reads
records and their reasons only by name, counts turns by their claims and lists runs oldest first.

A run's state comes from synthetic records in a temporary store, judged on a virtual clock where time matters: a fresh
summary keeps a turn visible even when the reader cannot see the supervisor process, quiet time comes from the
supervisor's account of the latest event, and a bounded wait ends at its bound on the runs' clock while telling its
progress. The state laws cover running, lost, succeeded, failed, exhausted, stopped, timed-out, a launch under way, a
launch whose launcher ended after starting it, and a supervisor that never started. A turn stopped while still being
launched is never started. `send` accepts mail while a turn runs and refuses an ended run with no session. Each CLI gets its own argument vector for a first and a resumed
turn, and the prompt travels as stream JSON or an app-server turn on standard input. Codex and Antigravity model listings parse, and so does each CLI's
sign-in report. An unreadable defaults file refuses a run that would use it.

`AgentPermissionLawTests` checks Codex launch arguments after a linked
worktree moves, rejects a copied Git pointer and exercises the tracked
commit hook through real commits. `TurnBoundaryLawTests` pushes commits that
skipped it and checks that `pre-push` refuses them. See the [hook prerequisites](../../docs/contributing.md#one-time-checkout-setup).

`AgentSupervisorLawTests` runs a fixture executable that never reads its
large prompt. A virtual clock expires the explicit turn limit or the grace
after a success event while the prompt pipe is full. A stop written after
launch also ends the fixture even when the caller leaves the processes alive.

The contract laws validate every kind of answer (a full status with its relay, brief statuses, receipts, stats and a probe report)
against the schema the Operator advertises for it, check that states and reasons cross the wire by name, and keep the
probe's text to a line a run.

The relay laws use a scratch Git checkout and substitute a launcher that records a supervisor and a beat. They exercise
immediate and deferred hand-offs, the baton, per-leg commit counts, held requests and convergence without starting a
coding CLI, and the next leg `relay --wait` follows. Synthetic provider failures in `AgentRelayEndLawTests` exercise
cross-CLI handoff and same-CLI holds. Competing continuations and a send between end and settlement exercise
exclusive use of the chain. The stats laws cover token counts by class (fresh input, cache writes, cache reads, output)
across resumed sessions, each CLI's usage report with its unreported classes left unknown, group sums that count runs
without usage apart, a first count after linked worktree removal, a range kept when a turn ends (by its supervisor's
settlement or by `stop`) that a report reads once Git can no longer answer, and a cached range kept after Git can no
longer answer.
The prune laws remove ended runs by age on a virtual clock, keep active chains, and interleave deletion with launches
and sends. The verb laws check argument forwarding after `--` and
leave the shared run store untouched. A Git filter stalls a real worktree checkout
until the virtual five-minute deadline. The law checks the other worktrees,
registration and branches and retries the same name at the requested base.

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Streams

`Streams/<cli>/` holds event streams from Claude Code (`claude`), Codex (`codex`) and Antigravity (`agy`) on this
repository's first `puck agents` runs. Each line is an event the CLI wrote. Members the reader never looks at were dropped
(tool lists, signatures, rate-limit and account details, timestamps), long strings were clipped, and the Windows user
name was replaced. No stream file is synthetic. Branches no recorded stream reaches (Claude Code's error subtypes, empty
session ids from Claude Code and Codex, a clipped message) are one-event shapes written in
`AgentStreamReadingLawTests` and marked SYNTHETIC there.

| Stream | Turn |
|---|---|
| `init` (Antigravity) | First event of agents-docs turn 1. The session id is beside the nested model. |
| `retries` (Antigravity) | Last event of consult-agy turn 2, trimmed to the session, status and error. Generation retries ran out without an account refusal. |
| `first` | A first turn that wrote a file, committed it and replied with the commit. |
| `resumed` | The second turn of that session, replying without running anything. |
| `stopped` (Claude Code) | A turn that started a background sleep, reported success, and was ended by `puck agents stop`. |
| `failed` | A first turn asked for a model that does not exist. Claude Code reports `is_error` with subtype `success`, Codex reports `turn.failed`, and Antigravity reports an `ERROR` result with an empty conversation id. |

`Models/` holds what `codex debug models` (trimmed to three models, one hidden) and `agy models` printed on this machine.

## Verification

Run the suite from the repository root:

```powershell
puck lease build --holder <you> -- dotnet build tests/Puck.Cli.Agents.Tests/Puck.Cli.Agents.Tests.csproj -c Release
dotnet test --project tests/Puck.Cli.Agents.Tests/Puck.Cli.Agents.Tests.csproj -c Release --no-build
```

## Documentation

📚 [The puck command line](../../docs/reference/cli.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
