# Puck.Cli.Agents

Puck.Cli.Agents holds `puck agents` (`AgentsCommand`) and the shared run layer (`AgentRuns`, `AgentRunStore`, `AgentCli`, `AgentProbe`, `AgentSupervisor`, `DetachedProcess`) that discovers and drives coding-agent CLIs on the machine (Claude Code, Codex, Antigravity). `AgentProbe` reports installed CLIs, versions, sign-in state, models, quota, machine hardware and load, and running runs without choosing among them. `AgentRuns` starts, waits on, continues and stops multi-turn CLI sessions through a per-turn supervisor (`AgentSupervisor`, launched via `DetachedProcess` from a private copy of the CLI under the main checkout's `.claude/agents` store shared by every worktree), reading each CLI's event stream into one status so `puck agents` and the Operator MCP `puck_agent_*` tools operate on the same runs.

## Documentation

- [`puck agents`](../../docs/reference/cli.md#puck-agentscoding-agent-clis-and-runs)
- [Driving peer coding agents](../../.claude/skills/agents/SKILL.md) — terrain, CLI hazards, and brief/hand-back guidance.
- [Puck.Cli](../Puck.Cli/README.md) — the `puck` root that composes every verb assembly.
