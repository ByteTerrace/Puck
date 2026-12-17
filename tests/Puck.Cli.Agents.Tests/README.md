# Puck.Cli.Agents.Tests

These laws hold `puck agents` where no live agent is needed. Each CLI's event reader turns the streams that CLI wrote on
real turns into one reading: the session (never an empty one), success only from that CLI's own end-of-turn event, the
final message, the usage, an unfinished stream, a failed turn, and a line that is not JSON or is cut short. The run store
writes each record once, accepts only safe run ids, reads complete event lines only, and counts turns by their prompts.
A run's state comes from synthetic records in a temporary store, where a running supervisor is this test process:
running, lost, succeeded, failed, stopped, timed-out, a launch under way and a supervisor that never started. `send` is
refused while a turn runs and when no session was reported. `DetachedProcess.Quote` reads back through
`CommandLineToArgvW` on Windows. Each CLI gets its own argument vector for a first and a resumed turn, and the prompt
always goes on standard input.

No law starts a CLI or a supervisor or stops a running turn. `AgentsVerbLawTests` reads the checkout's shared run store
and writes nothing to it.

The suite links [the shared CLI test fixtures](../Shared/Cli/README.md).

## Streams

`Streams/<cli>/` holds event streams from Claude Code (`claude`), Codex (`codex`) and Antigravity (`agy`) on this
repository's first `puck agents` runs. Each line is an event the CLI wrote. Members the reader never looks at were dropped
(tool lists, signatures, rate-limit and account details, timestamps), long strings were clipped, and the Windows user
name was replaced. No stream is synthetic.

| Stream | Turn |
|---|---|
| `first` | A first turn that wrote a file, committed it and replied with the commit. |
| `resumed` | The second turn of that session, replying without running anything. |
| `stopped` (Claude Code) | A turn that started a background sleep, reported success, and was ended by `puck agents stop`. |
| `failed` | A first turn asked for a model that does not exist. Claude Code reports `is_error` with subtype `success`, Codex reports `turn.failed`, and Antigravity reports an `ERROR` result with an empty conversation id. |

## Verification

Run the suite from the repository root:

```powershell
puck lease build --holder <you> -- dotnet test --project tests/Puck.Cli.Agents.Tests/Puck.Cli.Agents.Tests.csproj -c Release
```

## Documentation

📚 [The puck command line](../../docs/reference/cli.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
