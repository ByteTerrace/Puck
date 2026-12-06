# Claude Code's git calls carry an incomplete GIT_CONFIG pair

**What breaks.** On the Steam Machine (SteamOS, Linux), every Agent tool call that needs a worktree is refused before the agent starts. That covers `isolation: "worktree"`, and the `specialist` and `implementer` agents, whose definitions isolate by default. Claude Code answers:

```text
Failed to resolve HEAD in /home/deck/Source/Puck: git rev-parse failed (git said "error: missing config value GIT_CONFIG_VALUE_4").
```

Git refuses an environment whose `GIT_CONFIG_COUNT` names more key/value pairs than are set, so the git process that Claude Code runs internally is handed `GIT_CONFIG_COUNT` of at least 5 with no `GIT_CONFIG_VALUE_4`. Agents with no worktree (`general-purpose`, `scout`) start normally, and git run through the Bash tool works.

**Where.** Claude Code 2.1.334 and 2.1.337 (native builds, `~/.local/share/claude/versions/`), SteamOS on the Steam Machine, in a session started with `/remote-control`.

Nothing outside Claude Code sets these variables:
- `env | grep GIT_CONFIG` in the Bash tool is empty, and so is `/proc/<pid>/environ` of the `claude` process.
- `.claude/settings.json` (whose `env` block sets only `MCP_TIMEOUT` and `MSBUILDDISABLENODEREUSE`), `~/.claude/settings.json`, the repository's and the global git config, and Puck's hooks and MCP launcher export none. `.claude/hooks/command-policy.ps1` names `GIT_CONFIG_COUNT` only to refuse a command that redirects git.

The binary builds `GIT_CONFIG_KEY_`/`GIT_CONFIG_VALUE_` pairs beside `url.https://…insteadOf` strings, near two feature-flag names (`tengu_gentle_brooks`, `tengu_dreamy_sundae`). That suggests a URL-rewrite pair added to its own git calls with a count that does not match the pairs it sets. This is unconfirmed: the source is not readable.

**Reproduction.** In a Claude Code 2.1.334 session on this machine, rooted at a Puck checkout, call the Agent tool with `subagent_type: "specialist"`, or with any agent and `isolation: "worktree"`. The call fails at once with the error above. Not yet reduced to a fresh repository or to another machine.

**What Puck does about it.** The partner session creates a lane's worktree itself (`git worktree add -b lane/<id> .claude/worktrees/<id> origin/<integration branch>`). It then starts the lane as a `general-purpose` agent pointed at that path, told to load the worktree's `delegate` skill. The workaround goes when an `isolation: "worktree"` agent starts on this machine.

**Report.** Filed as [anthropics/claude-code#113624](https://github.com/anthropics/claude-code/issues/113624). It gives the symptom and version, notes that the variables are absent from the parent process and the session's shell, and asks that `GIT_CONFIG_COUNT` match the pairs Claude Code sets.
