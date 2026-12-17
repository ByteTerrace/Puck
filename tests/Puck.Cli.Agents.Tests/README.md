# Puck.Cli.Agents.Tests

These laws hold `puck agents` where no live agent is needed. Each CLI's event reader turns the streams that CLI wrote on
real turns into one reading: the session (never an empty one), success only from that CLI's own end-of-turn event, the
final message, the usage, an unfinished stream, a failed turn, and a line that is not JSON or is cut short. The run store
writes each record once, accepts only safe run ids, reads complete event lines only, and counts turns by their prompts.
A run's state comes from synthetic records in a temporary store. A fresh heartbeat keeps a turn visible even when
the reader cannot see the supervisor process. A virtual clock measures quiet time separately from liveness.
The state laws cover running, lost, succeeded, failed, exhausted, stopped, timed-out, a launch under way, a launch whose launcher ended after starting
it, and a supervisor that never started. A turn stopped while still being launched is never started. `send` is
refused while a turn runs and when no session was reported. `DetachedProcess.Quote` reads back through
`CommandLineToArgvW` on Windows. Each CLI gets its own argument vector for a first and a resumed turn, and the prompt
always goes on standard input. Codex and Antigravity model listings parse, and so does each CLI's sign-in report.

The relay laws use a scratch Git checkout and substitute a launcher that records a turn and a heartbeat.
They exercise immediate and deferred hand-offs, the baton, per-leg commit counts, held requests and convergence
without starting a coding CLI. Synthetic provider failures in `AgentRelayEndLawTests` exercise cross-CLI
handoff and same-CLI holds. The verb laws check argument forwarding after `--` and leave the shared run store untouched.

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
puck lease build --holder <you> -- dotnet test --project tests/Puck.Cli.Agents.Tests/Puck.Cli.Agents.Tests.csproj -c Release
```

## Documentation

📚 [The puck command line](../../docs/reference/cli.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
