# Reviewing a whole folder

Use this only for a folder review. One writer keeps the prose together. Fresh readers
check it against the code and against what the folder said before. The most useful
finding may be a program that disproves a promise.

## Set up once

Work in the assigned checkout. Record the starting revision, scope, limits and end
of the run. Keep the untouched files with their relative paths in `out/prose/original/`.
Include subfolders. List the files, public declarations, tests and any machine-readable
lines that look like comments. Record pre-existing changes separately.

Give each reader [Comments](../SKILL.md), its role below and the same short brief.
In `out/prose/folder.md` name the folder, its callers, what counts as code, the starting
revision and a question a caller could reasonably get wrong. Point to a nearby entry
whose terms and claims you checked. If the whole folder is in doubt, pick a similar
operation outside it, for instance [Queues.used](../../../../src/std/collections/queues.puck).
For a historical run take examples available at the start. Give readers the text of
the brief and role directly if those files are absent there.

Include these limits in every brief.

- Read only this checkout, the original, your assigned material and your own notes.
  For history use ancestors of the starting revision only. No other checkouts, reports,
  later commits or evals. Work alone. Only the lead assigns readers and handles Git changes.
- Only the writer and second reader edit the folder, one at a time. Change comments alone.
  Keep formatting outside them, LF, directives and all executable text, including tests.
- Give each role a private directory under `out/prose/` named for that role, including
  separate `audit-a` and `audit-b`. Write only there apart from permitted edits. Remove
  your own disposable previews when done. Keep evidence and list any scratch files left.
- Report discrepancies as described below. Respect `out/prose/settled.md`, initially
  empty. Challenge a ruling with evidence in your report. Leave the passage for the lead.

Keep reports, inventories, scratch copies, logs and reproductions in the assigned
directories. Keep the lead's material under `out/prose/lead/`. Pass only the named inputs
to each fresh reader. Nothing has to move outside the checkout.

## One pass

Use fresh sessions for independent reads. With [puck-agents](../../../../tools/agents/README.md)
use `start --brief` for a file. Give each task a stopping point.

1. [Writer](writer.md). Review every comment and public declaration.
2. [Second reader](second-reader.md). Give the original and edited sources without the
   writer's report. A different available model is fine. Independence matters more than make.
3. [Two auditors](auditor.md). Both read the same frozen result and original independently.
   Neither edits the source. Wait for both before judging.
4. [Settling](settling.md). After ruling, send the writer the settling brief and
   `out/prose/findings.md` with the accepted findings only. For a continuing session use
   `puck-agents send <id> --prompt "Read .claude/skills/comments/references/settling.md and out/prose/findings.md."`
   Adjust the path if the brief was supplied separately. A fresh writer can use the same files.

After each editing stage compare with the previous snapshot. At the end also compare
with the original. See the checks below. Keep the reports until the outcome is written.

## When evidence disagrees

A reader gives the location, exact claim, expected and observed or predicted results,
and the smallest input they can find. Distinguish a prediction from a run. Leave a disputed
contract in place while it is checked. This rule applies to every role.

Before settling, the **lead** checks discrepancies from all reports, including their own.
For a behaviour claim put a small program under `out/prose/lead/`. Put an `example` after a
declaration. Check a control and the disputed input on the recorded source. Keep the result,
diagnostic and program together. Recheck any new discrepancy at the end. A run which stopped
before reaching the example settles nothing.

- Check the promise against the specification, callers and tests. If the promise holds and
  the implementation fails, preserve the contract and report the fault separately with the
  program. An unfixed defect stays open. A comments-only assignment never expands to a repair.
  If the prose alone is false, correct it. Where intent is uncertain, record what would settle it.
- For a claim about a width, work out the reachable values. For a checker claim try the
  narrower expression on a separate copy, check it and read the diagnostic at that operation.
  For an instruction claim inspect `puckc ask Module.name --code` for the named build and target.
  Keep a supported reason for wanting an instruction. Correct any false claim that it is emitted.
  Call a compiler defect only against an actual requirement.
- Combine **all** findings, including uncertain ones, in every category. Check each yourself.
  Record accepted, dismissed with evidence, or open with the missing check. For wording ask
  which fact a reader would miss or misread. Leave a matter of taste alone. Put decisions and
  evidence in `settled.md`. In `findings.md` give the location and required correction.
  Quote any lost clause and say where its meaning belongs.

## Check and stop

Review the full diff and file list for added, removed and changed lines, including blank
lines, directives and files outside scope. A deletion alone is a change. For an extra check
on each directory containing Puck files, from the checkout root use

    python .claude/skills/comments/scripts/comments_only.py <directory> --against-dir <matching-original-directory>

The helper scans direct children only, ignores blank lines and trailing whitespace and
counts novel comment lines. Check its exit status and reconcile files compared with the
inventory. Inspect anything it skips yourself. A failed or empty comparison cannot clear
an edit. If Python is absent compare every line and file by hand. No check licenses a commit.

After settling, the lead runs the [applicable checks](../../puck-vnext/SKILL.md#tests) once
on the final tree, including `puckc check <folder>`, `puckc check --links` and
`puckc format --check <folder>`. Verify quoted examples in context. Record what ran, what
it covered and what remains open in `out/prose/outcome.md` with the revision, scope, stage
comparisons, rulings and reproductions. Stop after settling. Follow the assignment and
[AGENTS.md](../../../../AGENTS.md) for delivery. An empty audit cannot certify a release.
For a separate test of the process see [the replay](../evals/replay-maths/prompt.md).
