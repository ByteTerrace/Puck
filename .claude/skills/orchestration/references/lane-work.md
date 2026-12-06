# Lane work

Procedures loaded by [orchestration](../SKILL.md) for branches, delegation and long runs.
[AGENTS.md](../../../../AGENTS.md) holds who may push, merge and delete branches; these are the
procedures around those rules.

## Branches, commits and pushes

- Preserve unrelated work in a shared checkout. Stage explicit paths, check each staging result,
  and inspect the whole index before committing; an amend takes the index too. Prefer a separate
  commit when another task may have staged work.
- Commit subjects and bodies follow the [`delegate` skill](../../delegate/SKILL.md#finish)
  (`vulkan: …`), the lead's own commits included.
- A delegated session has exactly one long-lived working branch, and every brief it receives lands
  there. A brief starts by merging the integration branch's current tip into it.
- Create no per-review or per-batch remote branch, and no per-lane one except the backup of a
  finished lane branch that waits to merge (`lane/<id>`, [land in batches](../SKILL.md#land-in-batches)),
  deleted once it lands. A review pass runs in its own worktree detached at the lane's head, and its
  fixes become a follow-up branch for the next batch, never commits on the author's branch
  ([`review-passes`](../../review-passes/SKILL.md)).
- Worktrees live under the checkout's git-ignored `.claude/worktrees/<name>`, never at a drive
  root, a Codex or Antigravity lane's included (the owner's ruling).
- Before every push, account for each line the push deletes. After merging the integration tip,
  every line `git diff <integration tip> HEAD` removes must be one you meant to remove: an
  unexplained deletion is someone else's work lost in a merge or squash, and green suites prove only
  the behavior they cover. `puck landing loss --against <tip> --base <authoring base>` makes the same
  check mechanically from Git state alone. To squash, reset to the commit your work started from,
  never to a remote ref that may have moved.
- Every commit carries the checkout's configured git identity, whoever made it. Establish a commit's
  origin from `git reflog` and by diffing it against what the remote already holds, never from its
  author line.
- The lead deletes a local branch only once `git cherry` shows its work landed and no worktree holds
  it.

## Delegated work

When you delegate, inventory the work first, assign each agent explicit file ownership and its
skills, and sequence edits to shared files. Each brief holds the whole task, the integration branch,
a finish line, a stopping condition, and a statement that the lane has no GPU grant
([what else a brief adds](../SKILL.md#write-and-track-assignments)). The finish line is the code
written and a build of what the lane touched, plus a named check that only reads its tree where the
change needs one; every run, look or feel check comes back as a verification request (AGENTS.md,
"Code first, verification after"). A stopping condition is a product call (what the engine should
do) or an owner-only action, never a look value (AGENTS.md, Authors rule) and never protection of a
file format, replay, checkpoint, ABI or recorded hash (AGENTS.md rule 5). The integrator inspects
the combined result and runs the batch's checks; a worker's report is evidence to check, not a
substitute, and a reported defect is checked against the current files before anyone acts on it.

A delegate works under the [`delegate` skill](../../delegate/SKILL.md) and
[AGENTS.md's delegate rules](../../../../AGENTS.md#when-you-are-the-delegate). Choose the launch path
from the [launch capability table](../SKILL.md#launch-capabilities), not from assumptions about a
model family.

A read-only brief (a review, an audit) makes no commit, so its output must outlive the lane:

- A Claude lane with a worktree of its own cannot write outside it, and the harness removes that
  worktree when the lane ends, so its findings travel in full in its hand-back and the lead saves
  them on arrival. The agent types whose `.claude/agents/*.md` sets `isolation: worktree`
  (`specialist`, for one) always get one, whatever the launch passes, so a findings path a brief
  names in the lead's checkout is refused and one inside the agent's worktree is deleted with it.
  A file lost that way is rebuilt by replaying the agent's `Write`, `Edit` and heredoc calls from
  its transcript, `~/.claude/projects/<project>/<session>/subagents/agent-<id>.jsonl`.
- A findings-only Codex pass launched with `--sandbox read-only` can write no file, so its brief asks
  for the findings in full as its final message, and the lead saves that message from the lane log
  when the process exits.
- Every other read-only lane (a `reviewer` in the lead's checkout, a Codex lane with write access, an
  Antigravity lane) gets a findings path in its brief, in a place no harness removes on its own, and
  its hand-back repeats the findings in short. An Antigravity lane's path is inside the worktree the
  lead created for it. A writable `codex exec` lane's command hook sometimes refuses a write outside
  its worktree, so its brief also names `<worktree>/.claude/scratch/<lane>-findings.md` as the
  fallback.

The lead checks the named paths when the lane ends and copies the findings out before removing the
worktree.

## Running long tasks

When a step needs no input from the owner, keep going, and put status notes in the message that
carries the next action. Stop and ask only when the work cannot continue without the owner or before
an owner-only action (AGENTS.md, "How the team works"). Decide, deliver the work in batches
on your working branch, and report each decision with its evidence; the owner reviews delivered
batches and raises objections there. Never ask permission because a change is large, never settle
for a cheaper patch over the structurally right fix, and never offer a change that makes the engine
healthier or faster as something to discuss: state it as the plan and do it, delegating it if it is
large. Acknowledge an instruction in a line rather than restating it.

Waiting on a job follows the [`delegate` skill](../../delegate/SKILL.md#finish), for the lead as for
lanes: one watcher per job with an end condition, no polling of a job that reports its own exit. In
Claude, a command started in the background reports when it exits, and Monitor watches what you need
to see mid-run. Codex uses yielded exec sessions and `write_stdin` to collect progress and
completion; Antigravity uses its command's completion handle or a foreground run with an adequate
timeout. Neither assumes Claude's Monitor or exit notices.

For a run with many parts, keep a checklist under `<worktree>/.claude/scratch/<lane>-*`, named for
the run, tick items as they finish, and add what you find. A question the owner has settled stays
settled unless new evidence contradicts it; then say what the evidence is.

End a run with the three headings AGENTS.md names, which the
[`delegate` skill](../../delegate/SKILL.md#finish) defines (**Needs you** holds the decisions a lane
could not make and its verification requests). In research reports, mark anything you could not confirm and say where you looked.
