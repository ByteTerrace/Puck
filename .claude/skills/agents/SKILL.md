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

`puck agents probe` (or `--json`, and Operator MCP `puck_agents`) reports live what this machine currently offers:

- each CLI's install status, path, version, sign-in state, models where listed (`codex debug models` with efforts/default; `agy models` with slugs and names, no effort list; Claude Code lists no models and accepts aliases such as `opus` or `sonnet` or full names), and quota where reported (`agy usage --json`);
- host readings: cores, available/free memory, free disk, CPU %, GPU memory and holder (populated when a GPU holder is detected), and live admitted GPU/heavy holds from `HostProbe`;
- active runs whose latest turn is `running`.

Neither `puck agents` nor the MCP tools choose a CLI, model, effort, permission mode, or concurrency; unset `--model` or `--effort` keeps each CLI's own configured default, and the caller decides from the probe and the work.

## Two doors to the same runs

The `puck agents` CLI and the Operator MCP `puck_agent_*` tools operate on the same `AgentRuns` store and can read or drive each other's runs interchangeably.

| Operation | `puck agents` CLI | Operator MCP |
|---|---|---|
| Probe machine, CLIs, quota & running runs | `puck agents probe [--cli <name>]... [--json]` | `puck_agents` |
| List runs (oldest first) | `puck agents list [--running] [--json]` | `puck_agents` |
| Start a run (turn 1) | `puck agents start --cli <cli> (--brief <file> \| --prompt <text>) ...` | `puck_agent_start` |
| Read status, activity, commits & logs | `puck agents status <id> [--json]` | `puck_agent_status` |
| Wait for the latest turn to end | `puck agents wait <id> [--seconds <n>] [--json]` | `puck_agent_wait` |
| Continue in the same CLI session | `puck agents send <id> (--brief <file> \| --prompt <text>) ...` | `puck_agent_send` |
| Stop a running turn and process tree | `puck agents stop <id> [--json]` | `puck_agent_stop` |

See [`puck agents`](../../../docs/reference/cli.md#puck-agentscoding-agent-clis-and-runs) and `puck agents <subcommand> --help` for full options (`--worktree`, `--new-worktree`, `--base`, `--model`, `--effort`, `--name`, `--timeout`, `--arg`, `--wait`). The supervisor always delivers the prompt to the peer CLI on standard input; passing `--brief <file>` or `--brief -` (stdin) avoids the caller's shell command-line limit as well, while `--prompt <text>` still travels on the launcher's command line.

**When MCP tools are the only detached door:** Inside a sandbox that places every shell command in a job that terminates its processes when the command returns (such as Codex's Windows sandbox, or other non-breakaway job hosts), `DetachedProcess` cannot break away (`detached: false`) and a non-waiting `puck agents start` or `send` loses its supervisor when the command returns. In that environment, the Operator MCP `puck_agent_*` tools (whose server runs outside the command sandbox) are the door for detached runs; alternatively, `--wait` keeps the launcher command alive for the whole turn without changing `detached`.

## Run states and judging completion

| State | Meaning |
|---|---|
| `running` | A launched turn (`turn >= 1`) has no end record yet and either its supervisor (PID + start ticks) is alive or its launch record is missing/unreadable. |
| `succeeded` | The turn exited **and** the CLI's own end-of-turn event reported success (`result` with `is_error: false` and `subtype: "success"` for `claude`; `turn.completed` for `codex`; `result` with `status: "SUCCESS"` for `agy`). Exit code `0` alone is not success, and a succeeding end-of-turn event still yields `succeeded` even on a nonzero exit code. |
| `failed` | The supervisor recorded `not-started` after `turn-<n>.json` existed, the CLI exited without a succeeding end-of-turn event, or it emitted a failure event. |
| `stopped` | Ended via `puck agents stop` or `puck_agent_stop`; worktree, commits, and logs remain intact. |
| `timed-out` | Stopped by the supervisor after `--timeout <minutes>`. |
| `lost` | No launch record exists yet (`turn == 0`, including when `start` failed to spawn the supervisor), or no end record exists and the supervisor is gone (machine restart, external kill, or a non-detached launch ended by the caller's sandbox). |

`state: "succeeded"` only proves the CLI emitted a succeeding end-of-turn event: a peer can report a clean turn while leaving uncommitted edits, declining a task, or ending early after backgrounding a command. `status` and `wait` surface `commits` (when the worktree had a `HEAD` baseline), `uncommittedFiles`, the full `message`, and paths to the turn's files (`prompt`, `events`, `stderr`, `supervisor`) so the caller can verify the actual outcome.

## Hazards from real runs

- **Claude Code (`claude`) background tasks & non-interactive permissions:** Claude Code can push long shell commands into the background and emit an early `result` (`subtype: "success"`) while work is still running. On Windows, `AgentSupervisor` assigns the started CLI to a `ChildProcessJob` (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) when job assignment succeeds, so ending, timing out, or stopping the turn terminates descendants including orphaned background tasks whose launcher already exited; on platforms without jobs, ordinary exit performs no descendant kill and timeout/stop kills the process tree best-effort. Note in a brief if commands should stay in the foreground so the peer does not end its turn with work still in flight. `claude` also launches with `--permission-prompts none`, so any tool call requiring interactive approval is denied immediately rather than hanging.
- **Codex (`codex`) sandbox & linked worktrees:** Under Codex's Windows sandbox, shell commands run in a non-breakaway job (`detached: false`), so detached runs need `puck_agent_*` MCP tools or `--wait`. In linked worktrees, git commits need write access to the main checkout's common `.git` directory, leases need `.claude/leases`, and creating/updating runs writes `.claude/agents` (reading `status`/`list`/`probe` does not); without those absolute paths under `[permissions.puck.filesystem]` (and top-level `default_permissions = ":workspace"`) in `~/.codex/config.toml`, `git` hits `index.lock: Permission denied` until auto-review escalates. Resumed turns (`codex exec resume`) keep turn 1's working directory and sandbox.
- **Antigravity (`agy`) command sandbox:** In observed runs, Antigravity's default command sandbox blocks writes outside the worktree (including the main checkout's common `.git`, `.claude/leases`, and `.claude/agents`) and network access, so briefs expecting `git`, builds, or `puck` verbs often specify `BypassSandbox: true` for those commands.
- **Supervisor binary locking:** A turn's supervisor can run for hours. `AgentRuns` copies the CLI once per build into `.claude/agents/.cli/` via atomic staging and rename and launches detached supervisors from that copy so they do not lock build outputs or global-tool reinstalls; a waiting launcher (`--wait` or `wait`) still holds its own binary open until it exits, and commands the peer runs can hold build outputs.
- **Shared-machine resources:** `puck agents` acquires no lease on a peer's behalf; peer runs share CPU, disk, and GPU with the caller, and any heavy or GPU commands the peer invokes go through `puck lease` and host admission (which allow shared admission slots unless `--exclusive` or `quiet` is held).

## Briefs and hand-backs

Any readable file (`--brief <file>`), stdin (`--brief -`), or inline `--prompt <text>` works; placing long briefs in a scratch file avoids shell escaping and length limits. Context that lets a peer act without guessing includes:

- the goal, exact scope (paths or diff range such as `git diff <base>..HEAD`), and whether the peer is read-only or expected to edit and commit;
- verification commands or gates expected before finishing;
- relevant CLI constraints (for example foreground execution, sandbox bypass for out-of-worktree git/build/puck commands, no pushing, or off-limits files);
- what the caller wants in the hand-back (what changed or review findings, exact verification commands and outcomes, what was not verified, and blockers or surprises).

## References and routing

- Reference manuals: [`puck agents` CLI reference](../../../docs/reference/cli.md#puck-agentscoding-agent-clis-and-runs), [`Puck.Cli.Agents`](../../../src/Puck.Cli.Agents/README.md), [Machine setup](../../../docs/contributing.md#coding-agent-clis).

| Skill | Use when the task involves |
|---|---|
| [tooling](../tooling/SKILL.md) | CLI wiring, `puck setup`, host admission, and `puck lease`. |
| [world-operator](../world-operator/SKILL.md) | Booting, scripting, testing, or capturing live Worlds via MCP or CLI. |
| [puck-world](../puck-world/SKILL.md) | World C# runtime, including World agents (`Puck.World.Agents`, `Puck.World.AgentBridge`). |
