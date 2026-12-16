---
name: agents
description: >-
  Use when handing work to, continuing, or getting a review from another coding
  agent (Claude Code, Codex, Antigravity) via puck agents or puck_agent_* tools.
  Not for World agents (Puck.World.Agents, Puck.World.AgentBridge).
---

# Driving peer coding agents

## Peers and live probe

Every coding agent on a machine — Claude Code (`claude`), Codex (`codex`), and Antigravity (`agy`) — can start, wait on, continue, and stop runs of its peers. All runs share one store under the main checkout's `.claude/agents/<id>/`, readable from every worktree and later session.

Inspect what this machine currently has before launching work:

```text
puck agents probe          # human-readable machine load, CLIs, models, active runs
puck agents probe --json   # same live report with full model efforts, quota, leases
```

The Operator MCP tool `puck_agents` reads the same live probe and active runs. `puck agents probe` queries each CLI directly (`--version`, sign-in status, `codex debug models`, `agy models`, `agy usage --json`; Claude Code lists no models and accepts aliases such as `opus` or `sonnet` or full names), samples host CPU, memory, disk, GPU memory, and leases, and lists running runs. Neither the verb nor the tools pick a CLI, model, effort, permission mode, or concurrency; unset `--model` or `--effort` keeps the CLI's configured default, and the caller decides from the probe and the work.

## Two doors to the same runs

The `puck agents` CLI and the Operator MCP `puck_agent_*` tools operate on the same `AgentRuns` store and can drive each other's runs interchangeably.

| Operation | `puck agents` CLI | Operator MCP |
|---|---|---|
| Probe machine, CLIs, quota & running runs | `puck agents probe [--cli <name>]... [--json]` | `puck_agents` |
| List runs (oldest first) | `puck agents list [--running] [--json]` | `puck_agents` |
| Start a run (turn 1) | `puck agents start --cli <claude\|codex\|agy> [--worktree <dir> \| --new-worktree <name> [--base <ref>]] (--brief <file> \| --prompt <text>) [--model <m>] [--effort <e>] [--name <id>] [--timeout <minutes>] [--arg <value>]... [--wait] [--json]` | `puck_agent_start` |
| Read status, activity, commits & logs | `puck agents status <id> [--json]` | `puck_agent_status` |
| Wait for the latest turn to end | `puck agents wait <id> [--seconds <n>] [--json]` | `puck_agent_wait` |
| Continue in the same CLI session | `puck agents send <id> (--brief <file> \| --prompt <text>) [--timeout <minutes>] [--wait] [--json]` | `puck_agent_send` |
| Stop a running turn and process tree | `puck agents stop <id> [--json]` | `puck_agent_stop` |

Prompts always travel on the CLI's standard input (`--brief <file>`, `--brief -` for stdin, or `--prompt <text>`), so long briefs hit no command-line length limit. `--new-worktree <name>` creates a worktree under the main checkout's `.claude/worktrees/<name>` on branch `<name>` and runs `puck setup` before launching.

**When MCP tools are the only detached door:** Inside a sandbox that places every shell command in a job that terminates all child processes when the command returns (such as Codex's Windows sandbox), `DetachedProcess` cannot break away (`detached: false`) and a detached `puck agents start` or `send` loses its supervisor as soon as the command exits. In that environment, use the Operator MCP `puck_agent_*` tools (the MCP server runs outside the command sandbox), or pass `--wait` to keep the command alive for the whole turn.

## Run states and judging completion

| State | Meaning |
|---|---|
| `running` | No end record yet and the turn's supervisor process (PID + start ticks) is alive. |
| `succeeded` | The turn exited **and** the CLI's own end-of-turn event reported success (`result` with `is_error: false` and `subtype: "success"` for `claude`; `turn.completed` for `codex`; `result` with `status: "SUCCESS"` for `agy`). Exit code `0` alone is not success. |
| `failed` | The CLI exited without a succeeding end-of-turn event, emitted a failure event, or failed to start (`not-started`). |
| `stopped` | Ended via `puck agents stop` or `puck_agent_stop`; worktree, commits, and logs remain intact. |
| `timed-out` | Stopped by the supervisor after `--timeout <minutes>`. |
| `lost` | The supervisor vanished with no end record (machine restart, external kill, or a non-detached launch ended by the caller's command sandbox). |

Do not judge a run on `state: "succeeded"` alone. Inspect `commits`, `uncommittedFiles`, and the full `message` returned by `status` (or `wait`), and inspect the turn's log files (`prompt`, `events`, `stderr`, `supervisor`) when anything looks incomplete: a peer can report a clean end-of-turn while leaving uncommitted edits, declining a task, or ending early after backgrounding a command.

## Hazards from real runs

- **Claude Code (`claude`) background tasks & non-interactive permissions:** Claude Code can push long shell commands into the background and emit an early `result` (`subtype: "success"`) while work is still running. On Windows, `AgentSupervisor` places each turn in a `ChildProcessJob` (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`), so ending, timing out, or stopping the turn terminates every descendant including orphaned background tasks whose intermediate launcher already exited; on platforms without jobs only the process tree is killed. Tell the peer in its brief to run commands in the foreground and wait for them so it does not finish its turn with work still in flight. `claude` also launches with `--permission-prompts none`, so any tool call needing interactive approval is denied immediately rather than hanging.
- **Codex (`codex`) sandbox & linked worktrees:** Under Codex's Windows sandbox, shell commands run in a non-breakaway job (`detached: false`), so detached CLI runs require `puck_agent_*` MCP tools or `--wait`. In linked worktrees, git writes and `puck agents` need write access to the main checkout's common `.git` directory, `.claude/leases`, and `.claude/agents`; without those paths configured in `~/.codex/config.toml`, `git` hits `index.lock: Permission denied` until auto-review escalates. Resumed turns (`codex exec resume`) keep the working directory and sandbox of turn 1.
- **Antigravity (`agy`) command sandbox:** Antigravity's default command sandbox blocks writes outside the worktree (including the main checkout's common `.git` directory, `.claude/leases`, and `.claude/agents`) and blocks network access. When a brief expects `agy` to run `git`, builds, or `puck` verbs, state explicitly that those commands need `BypassSandbox: true`.
- **Supervisor binary locking:** A turn's supervisor can run for hours. `AgentRuns` copies the CLI build once per build identity into `.claude/agents/.cli/` via atomic staging and rename and launches supervisors from that private copy, so live turns never lock build outputs or block `dotnet build` and global tool reinstalls.
- **Shared-machine resources:** Peer runs share CPU, disk, and GPU with the caller; heavy builds and GPU work still serialize through `puck lease` and host admission.

## Briefs and hand-backs

Put long briefs in a file under `.claude/scratch/` and pass `--brief <file>`. A brief the peer can act on without guessing states:

- the goal, exact scope (paths or commit range such as `git diff <base>..HEAD`), and whether the peer is read-only or expected to edit and commit;
- the verification commands or gates it must run before finishing;
- any execution constraints for that CLI (foreground commands, `BypassSandbox: true` for `agy`, no pushing, files not to edit);
- what the hand-back should report: what changed (or findings only for a review), what was verified with exact commands and results, what was not verified, and any blockers or surprises.

## References and routing

- Reference manuals: [`puck agents` CLI reference](../../../docs/reference/cli.md#puck-agentscoding-agent-clis-and-runs), [`Puck.Cli.Agents`](../../../src/Puck.Cli.Agents/README.md), [Machine setup](../../../docs/contributing.md#coding-agent-clis).

| Skill | Use when the task involves |
|---|---|
| [tooling](../tooling/SKILL.md) | CLI wiring, `puck setup`, host admission, and `puck lease`. |
| [world-operator](../world-operator/SKILL.md) | Booting, scripting, testing, or capturing live Worlds via MCP or CLI. |
| [puck-world](../puck-world/SKILL.md) | World C# runtime, including World agents (`Puck.World.Agents`, `Puck.World.AgentBridge`). |
