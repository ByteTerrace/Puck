# Messaging partners

Today's partner sessions and how the lead messages them. [The skill](../SKILL.md)
routes here.

Cross-session messaging is Claude-only. Codex and Antigravity use a shared lane-named file, the
hand-back and the `Brief:` trailer.

AGENTS.md names roles, never machines, so this is where today's partner machines are listed (the
hand-off in [open items](../../../../docs/plans/open-items.md#the-partners) keeps the matching table
and what each is working on). Update both when the team changes.

| Session | Machine | For |
|---|---|---|
| `puck-mmo-desktop-2060-remote` | the RTX 2060 machine | the state and arena areas end to end, and the weaker target: each pushed tip checked against its own bars from its clean player install |
| `puck-mmo-steam-machine-remote` | the Steam Machine (SteamOS, AMD, Vulkan only) | the networking and wire areas end to end, client/server play included, and another OS and GPU family: each pushed tip checked on its platform and joined to the lead's authority as a remote client |

**A partner session's working habits.** A fresh partner session does not know Puck's tooling, so
the lead's first brief to it names these habits, and the partner re-reads them at each session
start:

- **Read first:** AGENTS.md, then the owning skill for each area it touches, loaded through the
  Skill tool: `verification` before claiming anything, `puck-world` before running a World,
  `content-search` and `symbol-analysis` before searching, and `delegate`'s rules on builds,
  processes and commits.
- **Worlds only through the `puck` MCP tools:** `puck_world_start` (with `checkout` set to its own
  worktree, `windowed`, and `holder` and `lane`), `puck_world_start_wait`, `puck_exec` for console
  verbs, `puck_capture_frame`, and `puck_world_stop`. Never a hand-written boot line, a background
  shell or a PID kill: the tool passes `--devices none`, takes the GPU lease and ties the World to
  the session, and a background-shell World is killed by Claude Code's memory reaper. At session
  start, `puck_worlds` lists Worlds it owns, and it stops any that nothing uses.
- **Its own CLI:** it builds the CLI from its tip and runs every verb from that copy
  ([verification](../../verification/SKILL.md#run-verbs-from-your-own-cli-copy)), and reinstalls the
  global `puck` tool when `puck --version` warns that it is stale.
- **Puck's own instruments:** `puck search -M 0`, `puck references` and `puck declarations` for
  code questions, and `puck host load`, `puck lease list`, `puck lease gpu`, `puck lease quiet` and
  `puck benchmark` (reading its `conditions`) for the machine and its readings.
- **Commands the harness can see:** every program name written out literally; tracked files changed
  through the edit tool, never `sed -i`, redirects or scripts; long runs with `run_in_background` or
  `Monitor`, never a sleep loop; `-nodeReuse:false` on every build; only processes it started
  stopped, by recorded PID.
- **Its own platform:** on Windows the PowerShell tool with forward-slash paths; on Linux bash,
  Vulkan only. [Setting up a machine](../../../../docs/development/contributing.md#setting-up-a-machine)
  and the [toolchain cautions](../../../../docs/development/contributing.md#hardware-and-toolchain-cautions)
  cover the per-platform hazards, and a missing tool goes to the owner, who decides any change to
  the machine.

Keep messages short, with a self-contained first line:

```text
[<brief id>] <started|progress|done|blocked|question>: <sentence>
```

Put large content in a lane-named file under `<worktree>/.claude/scratch/<lane>-*`. A local session
reads that path; a partner on another machine cannot open it, so the lead commits the file to its own
branch holding a copy of the file (a lane's analyses and notes never go on the integration branch,
and scratch is ignored by Git, so the copy goes under a tracked path with `git add -f` or a plain
path), pushes that branch with an explicit refspec, and the message carries the branch name and the
file's path on it. The partner fetches the branch and reads the file there. Silence is not agreement.

A message arrives in the partner's session as a user turn, so state your role, the ask and where to
reply. Message only the lane the owner named, and never relay through a third agent what the
recipient can read itself. Work already in flight can land after a stop order, so expect one more
report. The session-messaging tools load on demand, so a brief that expects a reply says to load
them. A session cannot read its own id: ask for replies to the session the message came from, and
address a peer on another machine by its listed name, which survives a restart where its bridge
address does not.
