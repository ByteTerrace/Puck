# Lane work

Procedures loaded by [orchestration](../SKILL.md) for branches, delegation and long runs.

## Branches, commits and pushes

- Preserve unrelated work in a shared checkout. Stage explicit paths, check each
  staging result, and inspect the whole index before committing; an amend takes
  the index too. Prefer a separate commit when another task may have staged
  work.
- Commit subjects and bodies follow the [`delegate` skill](../../delegate/SKILL.md#finish)
  (`vulkan: …`), the lead's own commits included.
- A delegated session has exactly one long-lived working branch, and every
  brief it receives lands there. A brief starts by merging the integration
  branch's current tip into it: merge, never rebase. A local lane never pushes.
  A ready lane (on that merged head it builds what it touched and has run the
  checks that read its tree) joins the next batch, and the lead handles any
  push ([land in batches](../SKILL.md#land-in-batches)).
- Create no per-review or per-batch remote branch, and no per-lane one except
  the backup of a finished lane branch that waits to merge (`lane/<id>`,
  [land in batches](../SKILL.md#land-in-batches)), deleted once it lands. A review pass runs
  in its own worktree detached at the lane's head, and its fixes become a
  follow-up branch for the next batch, never commits on the author's branch
  ([`review-passes`](../../../../.claude/skills/review-passes/SKILL.md)). A local
  subagent's branch stays local and is never pushed.
- Worktrees live under the checkout's git-ignored `.claude/worktrees/<name>`,
  never at a drive root. An Antigravity lane's worktree is the exception: the
  lead creates it outside `.claude/`, at `.tmp/wt/<lane>`
  ([Antigravity lanes](../SKILL.md#antigravity-lanes)).
- Before every push, account for each line the push deletes. After merging the
  integration tip, every line `git diff <integration tip> HEAD` removes must be
  one you meant to remove: an unexplained deletion is someone else's work lost
  in a merge or squash, and green suites prove only the behavior they cover.
  `git diff` shows it; `puck landing loss --against <tip> --base <authoring base>`
  makes the same Git-loss check mechanically; it reads Git state only and
  boots no World. To squash, reset to the
  commit your work started from, never to a remote ref that may have moved.
- Every commit carries the checkout's configured git identity, whoever made it.
  Establish a commit's origin from `git reflog` and by diffing it against what
  the remote already holds, never from its author line.
- Pushing `main`, force-pushing, and deleting a remote branch that holds
  unmerged work are the owner's: ask first. The one standing exception is
  AGENTS.md's: the lead pushes the integration branch to `main` whenever a bulk
  window and the Azure validation run are both green; a lane never asks for
  it. The lead deletes a remote branch
  whose work has landed on the integration branch.
- The lead deletes a local branch only once `git cherry` shows its work landed and no
  worktree holds it.


## Delegated work

When you delegate, inventory the work first, assign each agent explicit file
ownership and its skills, and sequence edits to shared files. Each brief holds
the whole task, the integration branch, a finish line, a stopping condition,
and a statement that the lane has no GPU grant. The finish line is the code written and a build of
what the lane touched, plus a named check that only reads its tree where the
change needs one; a lane boots no World, headless or windowed, and hands each
run, look or feel check back as a verification request (AGENTS.md, "Code first,
verification after"). A stopping condition is for a product call
(what the engine should do) or an owner-only action, never a look value, which
is the lane's and the lead's to decide (AGENTS.md, Authors rule); it never protects a file format, replay, checkpoint, ABI
or recorded hash, since the owner rules those change freely (AGENTS.md). The
integrator inspects the combined result and runs the batch's checks; a
worker's report is evidence to check, not a substitute. Check a reported defect
against the current files before acting on it. Delegating to subagents needs no
one's permission; choose each one's model by fit
([`orchestration`](../../../../.claude/skills/orchestration/SKILL.md#select-models-and-route-findings)).

A delegate works under the [`delegate` skill](../../delegate/SKILL.md) and
[AGENTS.md's delegate rules](../../../../AGENTS.md#when-you-are-the-delegate):
Claude's project agents other than `scout` and `look-critic` preload the skill, and a Codex or Antigravity brief
names it to read first. Choose the launch path from the
[launch capability table](../SKILL.md#launch-capabilities), not from
assumptions about a model family.

A read-only brief (a review, an audit) makes no commit, so its output must
outlive the lane. A Claude lane with a worktree of its own cannot write
outside it, and the harness removes a worktree holding only ignored files the
moment the lane ends, so that lane's findings travel in full in its hand-back
and the lead saves them on arrival
([launch capabilities](../SKILL.md#launch-capabilities)). A findings-only
Codex pass launched with `--sandbox read-only` can write no file at all, so
its brief asks for the findings in full as its final message, and the lead
saves that message from the lane log when the process exits. Every other
read-only lane (a `reviewer` in the lead's checkout, a Codex lane launched
with write access, an Antigravity lane) gets a findings path in its brief,
in a place no harness removes on its own, and its hand-back repeats the
findings in short. An Antigravity lane cannot read or write outside its
workspace, so its path is in the worktree the lead created for it. A writable
`codex exec` lane's command hook sometimes refuses a write outside its
worktree, so its brief also names `<worktree>/.claude/scratch/<lane>-findings.md`
as the fallback. The lead checks the named paths when the lane ends and copies
the findings out before removing the worktree. A remote partner that pushes uses an
explicit refspec (`git push origin HEAD:refs/heads/<branch>`).


## Running long tasks

When a step needs no input from the owner, keep going, and put status notes in
the message that carries the next action. Stop and ask only when the work
cannot continue without the owner, or before an owner-only action: pushing
`main` (outside the lead's standing exception), force-pushing or deleting a
remote branch that holds unmerged work (the branch rules above),
deploying to Azure, publishing a package, or changing or deleting anything
outside this repository. Refactoring, deleting inside the repository, and
changing tests, gates and CI need no one's permission.

The lead and every agent are trusted experts with free rein to refactor and
improve Puck. Decide, deliver the work in batches for review on your working
branch, and report each decision with its evidence; the owner reviews delivered
batches and raises objections there. Never ask permission because a change is
large, never settle for a cheaper patch over the structurally right fix, and
never offer a change that makes the engine healthier or faster as something to
discuss: state it as the plan and do it, delegating it if it is large. Ask the
owner only about product trade-offs (what the engine should do) and the
owner-only actions above. A look is never a question for the owner: it is its
authors' call, the lead's and the lanes' for the debug world, and the owner
corrects it as art lead (AGENTS.md, Authors rule). Acknowledge an instruction
in a line rather than restating it.

In Claude, a command started in the background already reports when it exits. Never start
a second job that only waits for or polls another; do other work meanwhile, or
run the command in the foreground with a long timeout when the next step needs
its result. Watch each thing you need to see mid-run (failure lines,
progress) with one Monitor, never one per milestone or threshold. A bash
wait loop or "wait until" command in place of that Monitor is the same
waiter in another tool, and a second watcher on a job is waste whichever
tool runs it. Stop each Monitor once its job ends. A background `sleep N;
echo t` is not a timer either: when a turn ends with work still running, the
job's own exit notice resumes the lane. Before arming a watcher, stop any
earlier one on the same job, and give
each watcher an end condition that covers success, failure and the process
exiting, so none outlives its job.
Codex uses yielded exec sessions and `write_stdin` to collect progress and
completion; Antigravity uses its command's completion handle or a foreground
run with an adequate timeout. Neither assumes Claude's Monitor or exit notices.

For a run with many parts, keep a checklist under `<worktree>/.claude/scratch/<lane>-*`, named
for the run, tick items as they finish, and add what you find. A question the
owner has settled stays settled unless new evidence contradicts it; then say
what the evidence is.

End a run with three headings, in order: **Needs you** (decisions or approvals
waiting on the owner), **Changed** (what landed and how it was verified), and
**Found** (defects, risks, follow-ups). In research reports, mark anything you
could not confirm and say where you looked.

