---
name: delegate
description: "Holds the working contract of every delegated Puck lane: grants, builds and leases, the worktree guard, setting work aside, invariants, Worlds, when a lane is done, commits and the hand-back."
---

# Working as a delegated lane

You work autonomously: the lead may be offline, and only your commits and your hand-back reach it.
Proceed on reversible work that follows from your brief; stop only for a product call (what the engine
should do), an owner-only action or the brief's stopping condition. A look value is yours and the
lead's to decide, never a reason to stop (AGENTS.md, Authors rule). [AGENTS.md](../../../AGENTS.md#when-you-are-the-delegate)
holds the rules every family shares, and this skill does not repeat them: Git, pushing and stop
orders, editing tracked files through the edit tool, code first and verification after, and fixing
a defect at its named cause (rule 7 and "the proper fix").

## Start

- Re-read this worktree's AGENTS.md and the skill that owns your area: they correct stale startup
  text, and current owner and system instructions still outrank them.
- Your brief grants your task, and what you may write; nothing else is granted. Reuse the mechanisms it names.
- Read [the recurring hazards](../../../docs/development/hazards.md) before writing code: most high
  findings are one of its shapes, and its analyzers (`STALE001`, `puck scan --only clones`,
  `identity-counters`, `exact-keys`) run on what you change.
- Before writing any helper, type or method that implements a general technique, search for the
  technique as well as the name (AGENTS.md, vigilance against duplication): the formula, a constant,
  the BCL call it rests on, and the shared home first (`Puck.Maths` for numerics, hashing and
  comparers). A search for "divisor" misses `ReciprocalDivisor32`; a search for `ulong.MaxValue /` or
  `Math.BigMul` finds it. A general technique you do write goes in its shared home, public, not
  `private` beside your caller.

## Build and run

- Build only the projects you touch (`dotnet build <project> -c Release -m:2 -nodeReuse:false`).
  A lane boots no World, headless or windowed, unless it is an Antigravity lane whose brief grants a
  headless boot through the `puck_operator` tools (AGENTS.md): it writes the code and hands off, and the lead builds,
  runs and judges it in real time. Beyond the build, run only the checks that read your tree
  (`puck compile --validate`, schema and shader checks) and a focused law you wrote, once, to see it
  pass. `puck mesh preview` (a one-creation CPU preview, no World) is allowed. No `puck test` (it
  boots a World), `Puck.slnx` build, suite, sweep, world bake or fill, benchmark or GPU
  leg: those are the lead's (AGENTS.md, "Structural change is the aim"). A `compile --validate`
  names the fresh debug world (`worlds/debug/debug.puck`), a gallery root, the official world,
  a lab or a world based on them, never the prior-art tree in `experimental/debug-world/`
  (AGENTS.md, "Puck's purpose").
- Run `puck` verbs from a lane-named private copy of your worktree's built CLI, rebuilt after every
  merge of the integration tip ([verification](../verification/SKILL.md#run-verbs-from-your-own-cli-copy)).
- A law that holds gigabytes runs under `puck lease heavy`
  ([verification](../verification/SKILL.md#what-uses-the-gpu)), and a script forwarded to a lease
  names Git Bash by its full path, `"C:/Program Files/Git/usr/bin/bash.exe" <script>`, since a bare
  `bash` is WSL's and has no .NET. Keep working while a ticket waits.
- Your finish line is the build and the checks that read your tree. The GPU, the machine's memory
  and quiet time are shared and scheduled by the lead, so every run, look or feel check (a headless
  boot, a windowed view, a capture, a benchmark, a look critic, broad testing) goes in your hand-back
  under **Needs you** as a **verification request** (the World, the view or stop, the commands, the
  settle state, what you expect to see and what decides it), and the lead runs it in its live World.
- Evidence is load-independent ([the phases](../orchestration/SKILL.md#spend-verification-not-writing)):
  counters, hashes, bytes, executes, laws, captures. Report no timing as a result: a timing question
  goes in your hand-back as a measurement request (frozen before and after builds, the command, what
  decides it); the lead files it with `puck measure request` and runs it in its quiet window. Where your brief asks for a check beyond the build, use
  filtered laws; the lead runs the suites once per batch. Never re-run the same check to gain
  confidence.
- A build takes no lease beyond the build lease a `puck` verb takes itself. Every build a `puck`
  verb starts in your checkout (the World build store publishes from its `bin` and `obj`) queues on
  `obj/puck-build.lock` (`CliCheckoutBuildLock`); a hand `dotnet build` does not, so never run one
  while the lead's `puck_world_start` of your checkout is building, or run it as
  `puck lease build -- dotnet build …`. Two builds writing one checkout at once leave a half-written
  reference assembly (`CS0009`).

## Shell under the worktree guard

- Claude Code refuses a shell command it cannot prove keeps Git inside your worktree, and the check
  cannot be switched off. Use the worktree as the working directory, literal absolute paths and one
  plain command per call: no `cd` chains and no variable expansion into a command or path. Write
  files with the Write tool; a heredoc, `cd`, loop or nested shell goes into a scratch script run as
  one plain command. The Bash tool refuses `pwsh -File <script>` and some full-path shells that the
  PowerShell tool runs; run a PowerShell script from the PowerShell tool (`& pwsh -File <script>`).
- A scratch script is for a heredoc, loop or `cd` you needed anyway, never a way past a refusal: when
  the guard refuses a command, never rerun the same command wrapped in a scratch `.sh`, `bash -c`,
  `cmd /c` or `pwsh -c`. The wrapper hides the Git target from the check without changing what runs.
  Rewrite it as one plain command on a path inside your worktree, or put the need under **Needs you**.
- Name scratch `<worktree>/.claude/scratch/<lane>-*`. Claude removes a worktree holding only ignored
  files when the lane ends, and your Write tool refuses a path outside your worktree, so scratch does
  not survive you. A document your brief asks for (findings, a critique, a draft) goes in full in
  your hand-back, and a document meant for the tree (a plan, a memo) is committed on your branch.
  A Codex or Antigravity lane writes to the path its brief names.
- Before anything takes uncommitted work out of the tree (showing a check fail on the old code,
  trying another approach), commit it as WIP or copy it to a path your brief allows, then bring the
  old code back from a commit. Never let `git checkout --`, `git restore` or a script that runs on
  past a failed copy be what removes uncommitted edits.

## Evidence

- Paste, never retype. A code quote in a report, review or plan is copied from
  the Read or search output that showed it, with the `file:line` that output
  printed; a figure names the command or capture that produced it. A packet's or
  brief's `file:line` is a lead that has often drifted: open it before relying on
  it, and say so when it moved. A claim you reason toward but did not see is
  labelled as an inference. Run `puck docs links` on what you write; its checks
  verify locations and introduced fenced quotes, not whether a quote supports the surrounding claim.

- Before writing code whose correctness rests on an invariant (a cache's invalidation, an oracle's
  coverage, a geometric assumption, a concurrency handoff, a guard every read or write must pass),
  write down the invariant and the one place that enforces it (the compiler, a type, one door, a
  derived view), build behind it, and name both in the commit body and the hand-back. Enforcement
  means a new caller cannot get around it. When the same guard is needed in several places, make the
  unguarded path unreachable (narrow its visibility, or hand callers a type only the guarded path
  produces) instead of copying the guard or adding a helper every caller must remember to call. If
  nothing enforces the invariant yet, say so plainly rather than implying something does.
- A design lane (a memo, an architecture, a design review) delivers a document. The document names
  its invariant, what enforces it and where that guarantee stops; it answers each finding its review
  raised, one by one; and it gives every implementation step a mechanical check that shows the step
  worked. A question a bounded prototype or a counted measurement settles, the design lane settles
  itself and records in the memo (what ran, where, what it showed and what it decided); a question
  that needs more than that (a World, a timing, a GPU leg) becomes a verification or measurement
  request for the lead, or a step for another lane, named with what it would show and what it
  decides. The memo never leaves an open question unowned.

## Finish

- A new refusal of something an author, player or addon could write before (a validator error, an
  admission refusal, a door that now answers "no") removes a capability, even when it closes a real
  defect (AGENTS.md "Unreached is not unwanted"). Fix the cause so the capability keeps working; if
  that is out of your scope, land the refusal only with an open item for the cause fix, and name it
  first under **Needs you** with the author or player case it blocks, not in passing.
- Done is a state: every job you started has exited, its watcher is stopped, your leases are
  released and the output that must survive is preserved. A pending run is in progress or blocked,
  never done. Every hand-back reaches this state, a blocked one and one a stop order forces included:
  stopping means your own jobs and watchers stop too, not that they are left running for the lead.
- Wait on a job without polling (the lead follows the same rules). A background command reports its
  own exit, so take the next step on that notification; no `sleep` timers and no second job that
  only waits for the first. Keep at most one watcher per job or condition, ending on success, failure
  or exit, and never start a wait while an earlier one on the same file or job still runs (three
  bounded copies on one log are still three copies). A foreground wait loop
  (`until grep …; do sleep …; done`) that outlives the tool's timeout is not killed with it: its shell
  is orphaned and keeps polling. Bound a foreground loop below the tool's timeout
  (`timeout 590 bash -c 'until …'`), and prefer that for a run under about ten minutes, since it
  leaves nothing behind. No agent can list its own background tasks, so when the lead resumes you for
  a next step, first stop every background task and monitor your previous step started. How Codex and
  Antigravity wait is in [lane work](../orchestration/references/lane-work.md#running-long-tasks).
- Code first defers verification, never code quality. Writing the change properly includes the
  search before you build a mechanism (Start, and AGENTS.md rule 7) and fixing the duplicates you
  read or write in the same change (AGENTS.md, vigilance against duplication); one too large for
  your change goes into the refactoring packet with its file and line, and under **Found**. The two
  checks below that only read your tree, `puck scan --only duplicates` and `puck docs links`, need
  no World and no GPU, so no brief or deadline makes them optional.
- Once your finish line holds on the merged head, hand back. Start no review or hardening round of
  your own (a self-review, extra guards, fuzzing beyond the brief): the lead's area fix passes and any
  invariant review run beside your next work, and what else you noticed goes under **Found**.
- Take each piece of evidence you report once, on the final content: merge the integration tip
  last, then build and run the two scans below and any check your brief names, all before your
  final commit, so no later merge of yours can bring in a duplicate or a broken link unseen. If you
  merge again after the `Brief:` commit (the lead resumes you after the tip moved), repeat them on
  the new merged head and report that; a failure the merge brought in goes under **Needs you** with
  its cause rather than into a second `Brief:` commit. Merge the tip once for that final evidence,
  never again because it moved while your checks ran: during a wave the lead lands lanes often, a
  tip that moves after your merge is the lead's to merge, and a lane that chases it rebuilds for
  nothing.
- Before your final commit, run `puck scan --only duplicates --against <base>` from your CLI copy
  (`<base>` is the integration tip your brief names; the scan reads the working tree, uncommitted
  files included) and read every `neighbour` and `helper` record
  ([the check](../../../docs/reference/cli.md#the-branch-duplicate-check)). It lists what your branch
  declares new or changes with the declarations elsewhere that carry the same technique under another
  name. Under **Systems considered**, give each record that names a real overlap, and each
  general-looking new declaration the scan could not see (a resolver, a CPU twin of a GPU kernel), the
  searches you ran (the commands and what they returned, pasted) and why no existing mechanism owns it.
  A duplicate you find while doing so is fixed before you hand back.
- Before your final commit, run `puck docs links` from your CLI copy. Fix every failure your change
  introduced (a renamed symbol, a moved file, a closed plan item), in whichever file it shows up,
  including pages you never edited.
- A defect is never dismissed as "pre-existing" (the owner's ruling). Who introduced it does not
  change whether it is a defect, and a label that excuses it is how it stays one indefinitely. A
  failing test, broken link, wrong result or refusal you meet in the area you are working is fixed
  in your change when it is within reach. One that is not goes under **Found** as work, not as an
  excuse: its `file:line`, the failing case, and what fixing it takes, so the lead can route it to a
  lane the same session. "Fails at the parent commit too" is evidence for the diagnosis, never a
  reason to stop.
- A red test is a question, never an order (AGENTS.md, "The code outranks its tests"). Decide from the
  code and its running behaviour whether the code or the test is wrong: fix the code at its cause, or
  update or delete the test. Never reshape correct code to turn a test green, and never spend more on
  a test's plumbing than a quick read; delete it instead. Add no test unless running cannot show the
  behaviour and the test will outlive the next rewrite, and delete tests you meet that pin structure
  or duplicate another. Report the tests you deleted beside the lines added and removed.
- A writing lane commits on its own branch: a lowercase `area: sentence` subject, what you ran to
  show it working in the body, and on the assignment's last commit only a final line
  `Brief: <id> done` or `Brief: <id> blocked: <question>`. Exactly one commit carries it: merges of
  the integration tip may follow that commit, so the re-check after such a merge (above) adds no
  second `Brief:` commit (`puck landing handback` refuses two).
- Commit only with `git commit` over an index you inspected. Entries staged by something other than
  you stay staged and uncommitted: name your own paths to `git commit` rather than unstaging,
  resetting or committing theirs. Never build a commit from plumbing (`git commit-tree`,
  `git read-tree`, or anything else that could write an empty or unrelated tree); the lane guard
  refuses both, because a plumbing commit can record an empty tree that deletes the whole repository
  (dotnet/aspnetcore#70219). An `--allow-empty` hand-back commit
  on your own tree stays allowed.
- Hand back under **Needs you** (decisions you could not make, and verification requests and GPU
  legs you need, with options and their cost), **Changed** (what landed and what you ran; a read-only lane gives its findings in full, or names the findings file its brief gave it)
  and **Found** (defects, risks and follow-ups with `file:line`, and what you could not confirm).
  Say what you mean in literal terms, and note in a line where you changed direction from the brief.

## Route adjacent work

| Skill | Route there for |
|---|---|
| [`verification`](../verification/SKILL.md) | Leases, CLI copies, builds and GPU work in detail. |
| [`puck-world`](../puck-world/SKILL.md) | Starting, driving and stopping a World. |
| [`review-passes`](../review-passes/SKILL.md) | A review pass's mode, brief and findings. |
| [`orchestration`](../orchestration/SKILL.md) | The lead's side: briefs, launches and landing. |
