# Launching Antigravity and Codex lanes

How the lead launches, watches and stops a non-Claude lane. [SKILL.md](../SKILL.md) holds when to
use each family ([the roster and routing](../SKILL.md#select-models-and-route-findings)) and the
launch capabilities table.

## Antigravity lanes

AGENTS.md sets Antigravity's place beside Claude's agents and Codex. Its models are
[in the models reference](models.md#the-antigravity-models).

- **Launch.** `agy -p "$(cat <brief>)" --model <slug> --effort <level> --output-format stream-json`,
  from a worktree the lead creates at `.claude/worktrees/<lane>`, as for any lane, writing to the
  lane log. Pass no `--settings '{"enableTerminalSandbox":false}'`: on Windows it changes nothing, and
  the auto-mode classifier refuses a launch that carries it. Builds run outside the sandbox through the
  allow list's `command(*)` ([contributing](../../../../docs/development/contributing.md#antigravity-user-settings)). Pass
  no `--mode`: headless flag validation rejects `--mode auto` before sign-in, and the user-level
  `agentMode: "auto"` applies afterwards. Set `DOTNET_CLI_TELEMETRY_OPTOUT=1`, since `dotnet` can die
  reading its telemetry device id. The launch goes in a reviewed script file that takes the lane,
  worktree, model and effort as arguments, because the worktree guard cannot read a
  `"$(cat <brief>)"` argument statically.
- **The owner's own session.** The lead can send a turn into the owner's open interactive Antigravity
  conversation, which the owner keeps open to watch the work (the owner's ruling): find its id with
  `agy conversations list` (status `active`), then run
  `agy --conversation <id> --print-timeout 60m -p "<message>"` (the timeout is a duration with its unit;
  a bare `3600` is refused). The `-p` goes last, because `-p`
  takes the next argument as its prompt. The reply comes back on stdout. The session's own context
  carries over, so it suits continuing work it already holds; it counts as a non-Claude lane on this
  machine.
- **Builds run outside the sandbox.** On Windows the terminal sandbox runs in every headless run,
  whatever `enableTerminalSandbox` says (auto mode turns it on), and inside it `dotnet` can neither
  write `obj/` nor read the user's NuGet.Config. A command an allow rule matches runs outside the
  sandbox without a prompt, but on Windows only `command(*)` matches
  ([antigravity-cli#619](https://github.com/google-antigravity/antigravity-cli/issues/619)), so the
  user settings carry it ([contributing](../../../../docs/development/contributing.md#antigravity-user-settings)).
  Without it every build falls to a sandbox-bypass request that the CLI's safety monitor allows or
  refuses unpredictably, and a refusal's text tells the lane to stop with its work uncommitted. So
  every Antigravity coding brief says to run builds and tests with `BypassSandbox: true`, and to
  commit as it goes. An Antigravity lane may boot a World when its work needs one (the owner's
  ruling): the workspace plugin gives it the `puck_operator` tools (`puck_world_start` with its
  worktree as `checkout`, `puck_exec`, `puck_world_stop`), headless unless the brief grants a GPU
  leg, and a probe lane booted and stopped the rules lab that way with no refusal.
- **The log.** `stream-json` writes one NDJSON line per step, so `puck lanes` sees progress through a
  long read phase. The final `result` event's `response` is the hand-back (in PowerShell,
  `Get-Content <log> | Where-Object { $_ -match '"event":"result"' } | ConvertFrom-Json |
  ForEach-Object { $_.result.response }`). A coding brief asks for a short edit plan written to the
  worktree in its first steps, then edits. The lead counts edit tool calls in the log and applies
  the Antigravity stall threshold ([no bad loops](../SKILL.md#no-bad-loops)).
  A run can also stall with its process alive and its log empty, so the lead watches the worktree for
  writes.
- **Commands.** Auto mode ignores the ask list; git-safety refuses pushes and shared-state Git
  operations. A headless run executes only commands its user-level allow list names; the
  owner-approved list allows every command
  ([contributing](../../../../docs/development/contributing.md#antigravity-user-settings)), and on a
  machine whose list is narrower the run auto-denies the rest and ends with no output, so a brief that
  deletes files there says to use `git rm`. A headless run also ends when the agent goes idle waiting
  on a background task of its own, leaving its edits uncommitted, so a brief tells it to build in the
  foreground.
- **Files.** Reading outside the workspace is auto-denied in headless mode, so the lead copies any
  shared brief, findings or facts into the lane's worktree, and the brief names workspace-relative
  paths only. The lead pre-builds the lane's CLI, copies it to `<worktree>/.tmp/puck-cli/` and names
  that path in the brief. A findings-only lane writes its file under its worktree's `.claude/scratch/`
  and leaves it uncommitted (a brief that says to commit it gets a force-add the next merge carries
  into the tree). The lead copies the file out before removing the worktree, because
  `git worktree remove` deletes ignored files without asking. Shared inputs that live only in ignored
  scratch are lost to another machine, so while lanes consume them the lead pushes them to a
  temporary `backup/` branch, deleted once the work lands.
- **Worlds.** An Antigravity lane whose work needs a World boots it headless through the
  `puck_operator` tools when its brief grants it (AGENTS.md, the owner's ruling). Such a brief says
  to read each `puck_operator` tool's input schema
  (`<appDataDir>/mcp/puck_operator/<toolName>.json`) before its first `call_mcp_tool`, to pass `world`
  on every call, and to wait for a start with `puck_world_start_wait` `timeoutMs` 60000 or more.
- **Setup.** The home policy is the block contributing records; login and trust material stay local.
  The workspace plugin exposes the MCP configuration because a bare `.agents/mcp_config.json` is not
  a discovery root.

## Codex lanes

A Codex coding lane is native `codex exec`, never the companion's `task` helper, whose sandbox cannot
write Git ([review-passes](../../review-passes/SKILL.md#before-launching) holds the companion's use for a
review-and-fix pass). Its models are [in the models reference](models.md#codex-models).

- **Launch.** Build and copy the lane's CLI as
  [verification](../../verification/SKILL.md#run-verbs-from-your-own-cli-copy) describes and run
  `dotnet <lane>-cli/Puck.Cli.dll agents link` in the worktree the lead created for it. Then launch
  `codex exec --cd <worktree> -m <model> -c model_reasoning_effort='"<effort>"' "$(cat <brief>)" < /dev/null`
  from a reviewed script file, keeping the output in a lane-named log. Without `< /dev/null` a
  background launch can stop at "Reading additional input from stdin..." and never start.
- **Permissions.** A native lane commits directly; git-safety and git.rules guard shared state.
  Linked worktrees need a grant to their common Git directory and the main checkout's shared lease
  directory; discover them rather than assuming one machine's paths. An untrusted Codex hook is
  skipped: review and trust each current definition, and re-review changed ones
  ([machine setup](../../../../docs/development/contributing.md#setting-up-a-machine)). A worktree another
  agent created can deny a Codex lane its `.git/worktrees/<name>` writes, so the lead creates it. A
  resumed Codex session keeps its launch sandbox: after changing permissions, start a fresh
  continuation instead of `--resume-last`.
- **World tools.** A lane that needs the `puck` tools launches without `--sandbox` or with
  `--sandbox workspace-write`; under `--sandbox read-only` it sees no `mcp__puck__*` tools. The
  repository's `.codex/config.toml` starts the same `puck` MCP launcher.
- **Decide design questions in the brief.** Codex lanes have stopped with `Brief: … blocked: how
  should …` on design questions. When a step's next move is an invariant-bearing design, the lead
  decides it in the brief (the rule, the invariant and its one door) or routes the design step to a
  Claude judgement lane; a second design-question stop in the same area changes the family.
- **Word a review brief for what it is.** Codex's safety filter can refuse a brief framed as an
  "adversarial security review" that asks it to "attack" a change, and can end a session that builds
  attack probes. A review of Puck's own access-control or disclosure code is a correctness review:
  say what the code intends, ask whether it does it, keep "attack" and "exploit" out, and ask for the
  findings file to be written as it goes. A session the filter ends hands its probes and log to a
  Claude lane rather than a rerun.
- **Capacity and stopping.** A run that ends `Selected model is at capacity` is retried once a few
  minutes later, then goes to Antigravity. Stopping a Codex lane means stopping its `codex.exe`
  process tree and the builds it started; stopping the background task that launched it leaves them
  running.
- The owner's own Codex Desktop thread holds a writer lock while it is open, so the lead never resumes
  it with `codex exec resume`; the lead and that thread talk through the owner or a file both read.

## Continuous second-opinion sessions

A second opinion (a review, a design read, a diagnosis read) comes from one continuous session of
the lead's own per family, Codex and Antigravity alike, kept for the whole campaign so it holds the
campaign's context and needs no fresh brief each turn (the owner's ruling). It reads and reviews
only: it never edits, builds, tests or boots.

- **Its worktree.** The lead creates `.claude/worktrees/<family>-second` once, from the integration
  tip, and moves it to the commit under review (`git checkout --detach <commit>`) before each turn.
  Each turn names that commit and the range to read.
- **Codex.** Start the session once, from a reviewed script, with
  `codex exec --cd <worktree> --sandbox read-only --json -m <model> -c model_reasoning_effort='"<effort>"' "$(cat <brief>)" < /dev/null`.
  The first JSONL event, `thread.started`, carries its `thread_id`. Send each later turn from the
  worktree with `codex exec resume <thread_id> "<message>" < /dev/null`; a resumed session keeps its
  launch's read-only sandbox.
- **Antigravity.** Start the session once from the worktree with
  `agy -p "$(cat <brief>)" --model <slug> --output-format stream-json` (the slug names the effort,
  such as `gemini-4-neon-xhigh`; `agy models` lists them), read its id from the stream's first event
  (`"event":"init"`, its `conversation_id`; `agy conversations list` does not list newest first), and
  send each later turn with
  `agy --conversation <id> --print-timeout 60m -p "<message>"`. Antigravity has no read-only mode, so
  the brief states the read-only rule.
- **The ids.** The lead keeps each session's id in its scratch notes for the campaign. A session
  that ends or loses its context is replaced by a fresh one briefed from the wave and the commits
  since; the owner's own Codex Desktop thread and Antigravity conversation are never used.
