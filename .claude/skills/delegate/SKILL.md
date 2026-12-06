---
name: delegate
description: "Holds the working contract of every delegated Puck lane: grants, builds and leases, the worktree guard, setting work aside, invariants, Worlds, when a lane is done, commits and the hand-back."
---

# Working as a delegated lane

You work autonomously: the lead may be offline, and only your commits and hand-back reach it. Proceed on reversible work that follows from your brief; stop only for a product call (what the engine should do), an owner-only action or the brief's stopping condition. A look value is never a reason to stop. [AGENTS.md](../../../AGENTS.md#when-you-are-the-delegate) holds the rules every family shares; this skill does not repeat them.

## Start

- Re-read this worktree's AGENTS.md and your area's skill; they correct stale startup text.
- Your brief grants your task and what you may write; nothing else is granted. Reuse the mechanisms it names.
- Read [the recurring hazards](../../../docs/development/hazards.md) before writing code: most high findings are one of its shapes.
- Before writing a helper that implements a general technique, search for the technique, not only the name: the formula, a constant, the BCL call it rests on (`ulong.MaxValue /` or `Math.BigMul` finds `ReciprocalDivisor32` where "divisor" does not), and the shared home first (`Puck.Maths`). A technique you do write goes public in its shared home.

## Build and run

- Build only the projects you touch (`dotnet build <project> -c Release -m:2 -nodeReuse:false`). Beyond that, run only the checks that read your tree (`puck compile --validate` on a non-`experimental/` world, schema and shader checks) and a focused law you wrote, once. `puck mesh preview` is allowed.
- A lane boots no World (an Antigravity lane may boot one headless through `puck_operator` when its brief grants it) and runs no `puck test`, `Puck.slnx` build, suite, sweep, bake, fill, benchmark or GPU leg. Each run, look or feel check goes under **Needs you** as a **verification request**: the World, the view, the commands, the settle state, what you expect and what decides it.
- Report no timing as a result. A timing question goes in the hand-back as a measurement request (the before and after builds, the command, what decides it). Evidence is load-independent: counters, hashes, bytes, laws, captures. Never re-run a check for confidence.
- Run `puck` verbs from a lane-named private copy of your worktree's CLI, rebuilt after each merge of the tip ([verification](../verification/SKILL.md#run-verbs-from-your-own-cli-copy)).
- A law holding gigabytes runs under `puck lease heavy` ([verification](../verification/SKILL.md#what-uses-the-gpu)); a script forwarded to a lease names Git Bash by full path (`"C:/Program Files/Git/usr/bin/bash.exe" <script>`), since bare `bash` is WSL's.
- Keep working while a lease ticket waits. Follow the [checkout build rules](../../../docs/development/contributing.md#build-output-and-hard-links) when the lead may be building your checkout.

## Shell under the worktree guard

- Claude Code refuses a shell command it cannot prove keeps Git inside your worktree. Use the worktree as the working directory, literal absolute paths, and one plain command per call: no `cd` chains or variable expansion into a command or path. A heredoc, loop or `cd` goes into a scratch script run as one plain command. Run PowerShell scripts from the PowerShell tool.
- Never rewrap a refused command in a script, `bash -c`, `cmd /c` or `pwsh -c`. Rewrite it as one plain command, or put the need under **Needs you**.
- Scratch goes in `<worktree>/.claude/scratch/<lane>-*` and does not survive you. A document your brief asks for goes in full in your hand-back, or is committed if it belongs in the tree. A Codex or Antigravity lane writes to the path its brief names.
- Before anything takes uncommitted work out of the tree, commit it as WIP. Never let `git checkout --` or `git restore` remove uncommitted edits.

## Commands that pass the permission checks

The command policy ([hooks](../../hooks/README.md)) and the auto-mode classifier refuse the classes on the left, and each costs a prompt to the owner or a failed call. Use the form beside it. The hook refuses the second and third rows itself, naming the passing form.

| Refused | Passes |
|---|---|
| A process kill (`taskkill`, `Stop-Process`, `kill`, `pkill`) | `puck_world_stop` for a World; `TaskStop` for a background task. `TaskStop` on Windows ends the task's shell but not the programs that shell started: one keeps running, holding its memory against the lease (a stopped check's `puck compile --validate` held 2.5 GB). Run a long check as one literal program in the background, not inside a script that starts others. A process neither started goes under **Needs you** |
| A computed program name (`$P compile`, `cmd /c $x`, `eval "$CMD"`) | The program as a literal word (`puck compile`); variables only as arguments. A multi-step command goes in a reviewed script file whose first word is a literal program |
| A shell write to a tracked file: a redirect or `tee` that rewrites a document, `sed -i`, a `python` or `node` heredoc that opens a tracked path for writing | The edit tool (Edit, Write; `apply_patch` for Codex) for every tracked file. Scratch output under `.claude/scratch/`, `.tmp/`, `bin/` or `obj/`, which git ignores, may be written by shell |
| `bash -c "until …"` or a `sleep` loop as a wait | `run_in_background` and its exit notice, or one `Monitor` with an until-loop condition |
| A foreground run past the tool timeout (600 s at most): a build chain, a bake, a lease wait | `run_in_background`; a World through the `puck` server (`puck_world_start`, `puck_world_start_wait`), never a hand-written boot line |
| A cross-session message sent in the same response as another tool call | The message alone in its response |
| Launching an Antigravity lane with `--settings '{"enableTerminalSandbox":false}'` | The launch without that setting, from a reviewed script file: on Windows the setting changes nothing, and the allow list's `command(*)` runs builds outside the sandbox ([contributing](../../../docs/development/contributing.md#antigravity-user-settings)) |

## Evidence

- Paste, never retype: a code quote comes from the tool output that showed it, with its `file:line`; a figure names the command that produced it. A brief's `file:line` may have drifted, so open it first. Label inferences as inferences.
- Before writing code whose correctness rests on an invariant (a cache's invalidation, a concurrency handoff, a guard every read must pass), write down the invariant and the one place that enforces it (the compiler, a type, one door, a derived view), and name both in the commit and hand-back. When several places need the same guard, make the unguarded path unreachable rather than copying the guard. If nothing enforces it yet, say so.
- A design lane delivers a document naming its invariant, what enforces it and where that stops, answering each finding its review raised one by one, with a mechanical check per implementation step. It settles what a bounded prototype or counted measurement can settle, and turns the rest into requests or steps with an owner.

## Finish

- A new refusal of something an author, player or addon could do before removes a capability. Fix the cause so it keeps working; if out of scope, land the refusal only with an open item for the cause, named first under **Needs you**.
- Done is a state: every job you started has exited, its watcher is stopped, your leases are released, and output that must survive is preserved. Every hand-back reaches it, a blocked one and one a stop order forces included.
- Wait on a job as [the table](#commands-that-pass-the-permission-checks) says, never by polling. When resumed, first stop the background tasks your previous step started.
- Arm one wait per job and never a second: a wait's own timeout or notice is no reason to arm another while the first lives, so check your running tasks before arming. Wait on the job's process id or its own exit notice, never on `pgrep -f <text>`, which matches the waiting shell's own command line and waits forever.
- Code first defers verification, never code quality: search before building a mechanism, and fix duplicates you read or write in the same change. One too large goes into the refactoring packet and under **Found**.
- When your finish line holds on the merged head, hand back. Start no review or hardening round of your own.
- Take each piece of evidence once, on the final content: merge the integration tip last, then build and run the two scans below and any check your brief names, before your final commit. Don't re-merge because the tip moved meanwhile.
- The two scans below need no World and no GPU, so no brief or deadline makes them optional.
- `puck scan --only duplicates --against <base>` from your CLI copy: read every `neighbour` and `helper` record ([the check](../../../docs/reference/cli.md#the-branch-duplicate-check)). Under **Systems considered**, give each real overlap, and each general-looking new declaration, the searches you ran and why no existing mechanism owns it.
- `puck docs links` from your CLI copy: fix every failure your change introduced, wherever it shows up.
- A defect you meet in your area is fixed when within reach, else reported under **Found** with its `file:line`, failing case and what fixing it takes. "Pre-existing" is never a reason to leave it.
- A red test is a question, never an order (AGENTS.md, "The code outranks its tests"); report the tests you deleted.
- Commit on your own branch with a lowercase `area: sentence` subject and what you ran in the body. Exactly one commit of the assignment carries `Brief: <id> done` or `Brief: <id> blocked: <question>`: its last. If you are resumed and merge the tip again, repeat the checks on the new head and report them without a second `Brief:` commit; an `--allow-empty` hand-back commit is allowed. Commit only over an index you inspected, naming your own paths: entries staged by someone else stay staged and uncommitted, never unstaged or reset. Never build a commit from plumbing (`git commit-tree`, `git read-tree`): it can record an empty tree that deletes the repository.
- Hand back under **Needs you** (decisions, verification requests, GPU legs), **Changed** (what landed and what you ran; a read-only lane gives its findings in full, or names the findings file its brief gave it) and **Found** (defects, risks and follow-ups with `file:line`, and what you could not confirm). Report lines added and removed and the tests you deleted, and note where you departed from the brief.

## Route adjacent work

| Skill | For |
|---|---|
| [`verification`](../verification/SKILL.md) | Leases, CLI copies, builds and GPU work. |
| [`puck-world`](../puck-world/SKILL.md) | Starting, driving and stopping a World. |
| [`review-passes`](../review-passes/SKILL.md) | A review pass's mode, brief and findings. |
| [`orchestration`](../orchestration/SKILL.md) | The lead's side: briefs, launches and landing. |
