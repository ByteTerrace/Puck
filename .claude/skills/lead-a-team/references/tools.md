# Where this runs

Checked against the documentation of the three tools on 2026-12-27. Features move fast: read the current page
before you lean on a detail.

## The same in all three

The skill (`SKILL.md` with `name` and `description`, and its files) and the role files. An agent of any tool finds
its rules because the brief names the role file by absolute path. There are no agent definition files: each tool
has its own format for them, and the role files need none.

Claude Code reads `.claude/skills`. Codex and Antigravity read `.agents/skills`, which here is a link to it. On a
checkout without links, name `.claude/skills` paths, which are the files themselves.

## Claude Code

- Start: the Agent tool with `subagent_type: general-purpose`, a `name`, and `model: sonnet` for writers. It runs
  in the background and reports when done. All writers work in one worktree, without `isolation`.
- Message or wake: `SendMessage` with the name or the id. Write the id on the team page: a name can fail after a
  restart, and `/clear` forgets which agent it named.
- A background agent's permission requests appear in the lead's session.
- Time the round with `/loop 15m <the round>`, or wait for reports and make the round at each.
- [Agent teams](https://code.claude.com/docs/en/agent-teams) (experimental, off by default) are not needed.
- [Subagents](https://code.claude.com/docs/en/sub-agents), [skills](https://code.claude.com/docs/en/skills).

## Codex CLI

- Name the skill: `$lead-a-team`. Recent versions do not show the model a skill's description by default.
- Ask for subagents in words; `/subagents` shows them. They take the parent's permissions. Choose the model in the
  request. A small one (`gpt-6-luna`) writes.
- `fullness.py` does not read Codex sessions. Relieve by hours and by signs of forgetting.
- [Skills](https://developers.openai.com/codex/skills),
  [subagents](https://developers.openai.com/codex/subagents).

## Antigravity (`agy` and the app)

- Name the skill: `/lead-a-team`. Workspace rules come from `AGENTS.md`.
- The lead starts members with `invoke_subagent` in the same workspace (`inherit`); `send_message` reaches them.
  `/schedule` can time the round. `/swarm` and `/teamwork` are its own team modes and do not read this skill's pages
  unless told to.
- `fullness.py` does not read its sessions.
- [Skills](https://antigravity.google/docs/skills), [subagents](https://antigravity.google/docs/subagents),
  [rules](https://antigravity.google/docs/rules).

## Agents of another tool as members

A lead in one tool can start members in another with [puck-agents](../../../../tools/agents/README.md):
`puck-agents start --cli codex --brief brief.md`, `send`, `wait`, `status`. The brief is the same as above.

## The scripts

They need Bash, Git and Python 3; on Windows run the `.sh` files with Git Bash. Each says its arguments with `-h`.
`fullness.py` reads Claude Code's own transcript files, whose format is not a documented interface.
