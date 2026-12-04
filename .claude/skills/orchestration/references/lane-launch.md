# Launching lanes: capabilities, Antigravity and Codex

What each launch route can do, and the rules a brief for a Codex or Antigravity
lane carries. [The skill](../SKILL.md) routes here; the launch commands are in
[the partner launch reference](partner-launch.md).

## Launch capabilities

The table describes configured capabilities and known launch behaviour; a grant is not proof a
command succeeded, so record runtime probes in the landing commit. The partner machines have only
Claude.

| Launch | Network | Git writes | Push | GPU | MCP | Hooks | Skills |
|---|---|---|---|---|---|---|---|
| Claude worktree agent | Harness permissions | Own-branch commits; own-tree isolation | Refused | None for a lane | Shared `puck` server | Project registration | `.claude/skills` |
| Antigravity `agy -p` | Web search (summaries) only; no page reader, no terminal network | Own-branch commits | Refused by git-safety | None for a lane | Workspace plugin registration (server `puck_operator`) | `.agents/hooks.json`; hooks start in `.agents/` | `.agents/skills.json` |
| Native `codex exec` | Configured on | Own-branch commits; checkout and common Git directory granted by profile | Refused for a lane | None for a lane | Project `puck` registration | Current definitions trusted through `/hooks` | `.agents/skills` link |
| Codex companion `task --write` | Sandbox has no network | `workspace-write` excludes Git; lead commits | Refused | No sandbox GPU | Project `puck` registration | Same per-user trust, on supported tool paths | Same link |

Codex and Antigravity resolve hooks, skills and rules from the worktree they run in, so before
handing an old branch to any lane the lead merges the integration tip into it, leaving conflicts for
the lane. Claude Code runs the main session's `${CLAUDE_PROJECT_DIR}/.claude/hooks` for every
worktree agent, whatever the agent's branch holds.

The lead drives Worlds through the `puck` MCP tools (`puck_world_start`, `puck_exec`,
`puck_world_stop`): they take the GPU lease for a windowed World, tie its lifetime to the session,
and need no stdin script. A lane starts no World (an Antigravity lane's granted headless boot aside); it may read and capture the live World through the
same server.

The lead's local agents can build on an unpushed lane head, so a dependent lane starts there before
the first lands; merge the landed head into it afterwards. Partners cannot see unpushed lanes: when a
partner designs against code that exists only on the lead's machine, send it those lanes' contracts
and answer its contract questions from the local code.

The lead runs any merge an agent is denied. Agents resolve conflicts in generated files by running
their generators, never by hand-merging: the world schemas, the portal's TypeScript, the model table
and the name registry (`puck schema --bootstrap`, one run for all four), the vocabulary page
(`puck vocabulary`), the console verb catalog (`puck verbs`, which boots a headless and a windowed
World over the gallery root, so a lane with a conflicted catalog asks the lead for it) and
`packages.lock.json` (`puck locks`). Work reaches `main` only under AGENTS.md's standing exception or
when the owner asks, never on a lane's request
([lane branch procedures](lane-work.md#branches-commits-and-pushes)).

## Antigravity lanes

AGENTS.md sets Antigravity's place beside Claude's agents and Codex. Its models are
[in the models reference](models.md#the-antigravity-models). The launch, the log, the sandbox and file rules are in
[the partner launch reference](partner-launch.md#antigravity-lanes); the rules a brief
must carry:

- Launch from a reviewed script file with `agy -p … --model <slug> --effort <level>` from a worktree the
  lead creates, and pass no `--mode`.
- Every coding brief says to run builds and tests with `BypassSandbox: true`, to commit as it goes, to
  build in the foreground, and to name workspace-relative paths only.
- The lead copies shared inputs into the lane's worktree, watches the lane log and the worktree for
  stalls ([no bad loops](../SKILL.md#no-bad-loops)), and copies a findings file out before removing the worktree.
- An Antigravity lane whose work needs a World boots it headless through the `puck_operator` tools
  when its brief grants it (AGENTS.md); no other lane boots one.

## Codex lanes

A Codex coding lane is native `codex exec`, never the companion's `task` helper, whose sandbox cannot
write Git ([review-passes](../../review-passes/SKILL.md#before-launching) holds the companion's use for a
review-and-fix pass). Its models are [in the models reference](models.md#codex-models).

The launch command, permissions and capacity handling are in
[the partner launch reference](partner-launch.md#codex-lanes); the rules a brief must carry:

- Launch `codex exec --cd <worktree> -m <model> -c model_reasoning_effort='"<effort>"' … < /dev/null`
  from a reviewed script file, in a worktree the lead created.
- Decide an invariant-bearing design question in the brief, or route that step to a Claude judgement
  lane; a second design-question stop in the same area changes the family.
- Word a review of Puck's own access-control code as a correctness review, never an attack.
- The lead never resumes the owner's own Codex Desktop thread with `codex exec resume`.
