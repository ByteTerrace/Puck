---
name: review-passes
description: "Runs a Puck review pass, findings-only or review-and-fix. Use for review briefs and scope ranges, Codex task flags (--write, --cwd), job status, findings, blockers, follow-up fix branches."
---

# Review passes

A review pass reads code adversarially and reports what breaks; in review-and-fix mode it also fixes what is local and clear. This skill owns the brief, the finding format, and how a pass's fixes become a follow-up branch. The lead's brief names the model and effort ([orchestration](../orchestration/SKILL.md#select-models-and-route-findings)).

## When a lane gets a review

- **Area fix pass:** a reader from another family takes an area as it is now, not a diff, and fixes what is local and clear. Antigravity (Neon, or Carbon for security) or Codex Sol over Claude-written areas, a Claude `specialist` over the others. No standing passes run (AGENTS.md); one runs where it pays.
- **Adversarial review** of a change is required only for a review-only class of [hazards](../../../docs/development/hazards.md#silent-invariants). The reviewer gets the diff and the author's claim, not the author's reasoning, and tries to break it.
- A pass runs beside the next work and never blocks a landing. Docs and world content get none.
- A pass fixes what it finds; a finding too large for it goes into its [work packet](../../../docs/plans/open-items.md#work-packets) with severity, owner, file, line and failing case, and a high one to the top of Next. A pass's fixes are a follow-up branch, never edits to the author's branch.
- **Findings-only** changes no source and commits nothing: the `reviewer` agent, an Antigravity lane, or `codex exec --sandbox read-only`. Use it for design reviews, invariant reviews and when the owner asks for a read-only review.
- **Review-and-fix**, the mode of area fix passes, works in a worktree of its own: the `specialist` agent, an Antigravity lane, or Codex Sol with write access. The installed Codex plugin's result-handling guidance not to auto-apply a review's fixes does not apply to this mode in this repository.
- An owner request starts a review with the owner's named model, even a same-family one.
- There is no second round. The lead reads the fix diff and rules on what is left: a scoped fix, an open item, or a dismissal with its reason.

## Before launching

- A findings-only pass reads revisions through Git's object commands and needs no tree, except an Antigravity lane, which cannot read outside its workspace and gets a worktree. A read-only Codex lane writes no file, so it returns findings in its final message.
- A review-and-fix pass runs in its own worktree under `.claude/worktrees/<name>`, detached at the lane's head, so the author keeps working. It pushes nothing. Never point it at another lane's checkout, never two passes in one worktree, and never a `--write` pass into a tree a running check builds from.
- Restore and build the review worktree first; the companion `task --write` sandbox has no network, so its brief says to build with `--no-restore`.
- Native `codex exec` and `agy -p` passes follow the [launch capabilities](../orchestration/SKILL.md#launch-capabilities). A review-and-fix Codex pass may run as the companion's `task --write` (whose sandbox cannot write Git, so the lead commits its WIP), always with `--model` and `--effort` (`low` to `xhigh` for Sol), `--cwd` set to the review worktree, and the brief as an absolute `--prompt-file`. `task --help` is sent to the model as a prompt.
- Wait on a companion job with `status <job-id> --wait`, never by grepping its log. Keep the launch's working-directory spelling for `status`, `result` and `cancel` (a `/c/...` launch is invisible to a `C:/...` query, so a job that looks missing is still running: never relaunch it); cancel with `MSYS_NO_PATHCONV=1` under Git Bash, and stop its app-server broker before removing the worktree.
- A companion pass can't read this conversation, so its brief carries every string, decision and path. A Codex pass that ends on a question has done nothing: answer it and continue with `task --resume-last`.
- A Claude findings-only pass is `reviewer`, in the lead's checkout, with base and head commits and a findings path. A Claude review-and-fix pass is `specialist` in its own worktree; its brief says to `git checkout --detach <lane head>` first and to commit WIP as `review: <lane> pass, unverified`.
- Write the brief to `<worktree>/.claude/scratch/<lane>-review.md` so the verifier can reuse it.

## The brief

In this order, each part short:

1. **Frame.** One sentence: an adversarial findings-only or review-and-fix pass, naming the domains the diff touches.
2. **Tree.** For findings-only, "Change nothing" and where findings go (an absolute path outside the repository, a workspace-relative path for Antigravity, or the final message). For review-and-fix, the worktree's path and head, "Edit only in this tree", and the launch's commit instruction: "don't commit" for companion `task`, or "commit WIP as `review: <lane> pass, unverified`" for a native writer or Claude pass.
3. **Scope.** An exact `git diff <base> <head>` with both as commits for a findings-only pass. Check ancestry with `git merge-base --is-ancestor` ([branches](../verification/SKILL.md#branches)). List the lane's commits and say "read each message". A merge of already-reviewed work is reviewed only for its conflict resolutions.
4. **Contract.** What the change claims, in the code's own names, the decisions already taken (so the pass doesn't reopen them), and the plan item that owns the work.
5. **Hunt.** Per area, scenarios that would break the contract, written before reading the diff: lifetime (use after release, teardown and device-loss order), boundaries (zero, maximum, wrap, first and last tick), silent results that should refuse by name, cadence and history, determinism (a float, clock or ambient randomness in simulation state), concurrency, C#/HLSL layout and barriers, persisted shapes read under a new meaning. Add the author's open questions and classes earlier passes found here.
6. **Evidence gathered**, so the pass reads instead of re-running.
7. **Rules block,** verbatim:

   ```text
   Repo rules: read AGENTS.md at the worktree root, docs/development/contributing.md, docs/development/documentation.md for docs, and the skills that own the areas the diff touches. This brief adds scope, authority, exceptions and the finish line.
   ```

8. **Instructions block,** verbatim, for the mode. Findings-only:

   ```text
   Hunt for problems that break the contract; landing proceeds independently of this review. Read only the revisions this brief names (git diff, git show, git log). For each problem give file:line, why it's wrong, a concrete failing scenario, a severity (high, medium or low), and whether you reproduced it or argued it from the source. Report every finding, marking the uncertain ones rather than dropping them; don't file style preferences or the suspended test requirements as defects. Change no file and no Git state, and build nothing. Write the findings to the path this brief names. End with a list, one line per finding: <id> file:line severity - summary. If you find nothing substantiated, say so plainly.
   ```

   Review-and-fix:

   ```text
   Hunt for problems that break the contract; landing proceeds independently of this review. For each give file:line, why it's wrong, a concrete failing scenario and a severity (high, medium or low). Fix it in the tree when the fix is local and clear; add a test only where running cannot show the fix and the test will outlive the next rewrite. Otherwise describe it. Compile every project you changed (dotnet build <project> -c Release -nodeReuse:false) and leave nothing that fails to compile. Don't run tests unless a finding can't be settled any other way, one heavy command at a time. Boot no World and run no GPU work (no puck test, puck canary, puck parity, or Puck.World runs); name what the lead should run. Follow the Tree paragraph's launch-specific commit instruction. End with a list, one line per finding: <id> file:line severity - fixed (files) | open (why) | dismissed (why). If you find nothing, say so plainly.
   ```

   For a documentation-only review-and-fix pass, append: "Edit only Markdown, eval case files, and XML comments; do not add tests. Check changed Markdown links and anchors. Build only when XML comments change."

Don't hand the pass a `puck affected` list, don't tell it to use the Codex CLI, and don't use the companion's `review` subcommand for a lane: it takes no brief.

## Running a pass

The reviewer's own rules, whichever family runs it:

- Read the named revisions through Git (`git diff`, `git show <rev>:<path>`, `git log`), never the working tree, which holds later batches. A code review with no named revisions is blocked: say so and stop.
- A findings-only pass changes no file or Git state and builds nothing. It may read and capture the live World, but not drive it. A finding that needs a build or World to settle is reported as argued, with what would settle it.
- Load the skill owning each touched area and read the code around every changed site and its callers.
- Hunt each [recurring hazard](../../../docs/development/hazards.md) by name, running its `puck scan` analyzer where one exists.
- Write a findings file with the edit tool, never a shell write, and repeat the findings in full in the hand-back. A pass with no edit tool writes no file and puts its findings in its final message.

## After the pass

1. **Read the result.** Check every finding against the current files; a finding is evidence, not a verdict. Read the fix diff's deleted lines. Dismiss a compatibility finding under AGENTS.md rule 5 and remove any shim the pass added. A sandbox that couldn't reach the SDK proved nothing about builds. The lead rules on each open blocker and places it in its packet. Findings never bounce between reviewer and author. A findings-only pass, or one that changed nothing, ends here: save its findings at once and place them in their packets. Never create an empty WIP.
2. **Commit the pass as a WIP** in its worktree (`review: <lane> pass, unverified`), kept local.
3. **Verify the fixes.** One agent in the review worktree builds each touched project with zero warnings and resolves each finding as verified, repaired or rejected with the reason. A law that passes with the fix withheld pins nothing. Doc-only fixes run `puck docs links` on the changed files.
4. **Replace the WIP**, rewriting only the pass's unpublished commits, with `area: sentence` commits on a follow-up branch at the pass's head, each naming the findings fixed and how each was shown working. The author's branch is never touched.
5. **Hand over.** Merge the integration tip into the follow-up branch, build what it touched, run `puck docs links` and `puck scan --only duplicates --against <tip>`, and it joins the next batch as an ordinary ready lane.

## Route adjacent work

| Skill | For |
|---|---|
| [`orchestration`](../orchestration/SKILL.md) | The reviewer's model and effort, and where findings go. |
| [`verification`](../verification/SKILL.md) | The landing bar, CLI copies and GPU legs. |
| [`rendering`](../rendering/SKILL.md) | Render-graph contracts and bug classes for a render hunt list. |
| [`maths-laws`](../maths-laws/SKILL.md) | A Maths lane's laws and mutation probe. |
| [`puck-world`](../puck-world/SKILL.md) | A World lane's document, authority and replay contracts. |
