---
name: comments
description: Bring the comments and public documentation of a whole folder of Puck sources to the standard of a release, without changing code. Use when the owner asks to document, clean up, review or rewrite the comments or prose of a folder such as src/std/text or src/compiler/passes, or asks whether its documentation is ready for 1.0. Not for a single comment or file, and not for the pages in spec/.
argument-hint: <folder>
---

# Documenting a folder

You are the lead. You write no comment yourself. You write one short page about the folder, start the readers,
keep a gate in front of every commit, judge what the auditors bring, and land.
The owner's rules in [AGENTS.md](../../../AGENTS.md) hold and are not repeated here.

## Who does what, and why

| Who | Does | Why it is there |
|---|---|---|
| The writer | Reviews every comment and rewrites what gains from it | One hand writes all the prose of the folder |
| The second reader, of another make | Reads the result without the writer's reasons and mends facts | It sees what the writer got used to in its own text |
| Two auditors, who do not read each other | Compare now with before, clause by clause, and change nothing | No reader does this unasked, and it is where lost reasons and wrong new numbers show |
| The writer again | Settles what the auditors found, and nothing else | Each repair is the next fault unless it is held to its list |

A reader who must work each stated number through the code beside it also audits the code. The first folder done
this way gave up three wrong results and a slow loop that no test had found. Expect such finds and
[give them their own way](#what-a-reader-finds-in-the-code).

## Before the first reader

1. **Which makes may read the code** is the owner's to say, since a reader of another maker is an outside service.
   [tools/agents](../../../tools/agents/README.md) starts them all. `puck-agents probe` tells who is signed in.
2. **A worktree and a branch** for the folder: `puckc worktree <name>`. Note the revision it starts from. Copy the
   folder as it is to `out/prose/original/` there, because Antigravity cannot reach Git in a linked worktree.
3. **The gate**, once on the untouched tree. It must say how many files it compared, and that nothing is new.

       python .claude/skills/comments/scripts/comments_only.py <folder> --against <revision>

4. **The page about the folder**, `out/prose/folder.md`, at most 25 lines, from reading the folder yourself:
   - The folder, and who calls it.
   - What a caller of this subject asks and cannot see in a signature. For fixed-point mathematics that was the
     exact value, its rounding and scale, the ends of a type, and how an operation fails. Write these as questions
     that a declaration answers where they arise. A topic that the page lists to be covered comes back as one
     sentence on every declaration: "the same bits on every machine" stood in 15 of 19 module headers.
   - What is code though it reads like prose, such as the rule lines of `operatorrules.puck`.
   - Three passages for the writer to write beside, as paths with line numbers: a module header, a public function
     that can fail, and a maintainer's note that gives a reason. Take them from a folder that has been through this
     (`src/std/collections` and `src/std/maths` were the first), as near in kind to this one as you find.
5. **`out/prose/settled.md`**, empty at first. It holds your rulings and the claims found false, one line each, and
   goes to every reader and auditor from then on. Each line says what was decided and why. A reader who thinks one
   wrong says so with evidence and does not undo it.

## The stages

A reader's brief is the page about the folder, then its role file, then the settled list. Start each with
`puck-agents start --brief`, from the worktree, and wait for it in the background. None of them commits.

1. **The writer**: [references/writer.md](references/writer.md).
2. **The second reader**: [references/second-reader.md](references/second-reader.md). It is told nothing of what the
   writer reported.
3. **Two auditors** at once: [references/auditor.md](references/auditor.md), each with a report file of its own.
   Cheap models do this well. They are read-only.
4. **You judge.** Take every finding that an auditor is sure of in its lists A and B, from both reports. See each
   for yourself in the code. One that does not hold becomes a line of the settled list, so that nobody raises it
   again. Read what lists C and D quote, and strike what is only taste.
5. **The writer settles**: [references/settling.md](references/settling.md), with the findings that stand. Send it
   to the writer's own run (`puck-agents send`), so that the same hand ends what it began. Where knowledge was lost,
   hand over the original clause as a quotation and say where it belongs. "Restore the lost fact" was answered
   four times with a new sentence about the same subject, and never with the fact.
6. **Land**, by the owner's rules. Say what was run and what was not.

After each stage, in this order: run the gate against the commit before, and only if it ends with 0 commit the
folder; then move the reader's notes out of the worktree, so that the next reader finds none of them.

    python .claude/skills/comments/scripts/comments_only.py <folder> --against HEAD \
      && git add <folder> && git commit -m "<the stage, and whose it is>"

The gate prints how many comment lines are new. That is the size of a stage, and it should fall steeply: for 19
files it was 713 for the writer and 20 for the second reader. A second reader that rewrites as much as the writer
did is writing a second voice into the folder. Look at what it did before you go on.

## When it is done

It lands after the writer has settled the first pair of audits. What is still open then goes on the issue list and
is mended forward like any fault. Polishing on a branch for round after round kept a far better text away from its
readers for three hours.

It is at the standard of a release when a pair of auditors, run on what has landed, are sure of nothing in A or B.
One auditor's count is no measure. Of two top tens from the same text, two findings were the same. An empty list
from one auditor says little. As the text gets clean the two begin to name the same few things, and that is the
sign that the end is near.

## What a reader finds in the code

The writer and the second reader list each place where a comment and the code disagree, with an input that shows it.
For each, write a small program and run it.

- If the code is wrong, mend it on a branch of its own with a case that fails on the old code, and land it apart from
  the comments. Put a line on the settled list: what changed, and that the comment describes the code as it is.
- If the compiler does not do what a comment says it does, that is a fault of the compiler. The comment stays, the
  fault goes on the issue list, and the settled list says so.
- If the comment is wrong, it is a finding for the writer.

## What goes wrong

| Seen | Against it |
|---|---|
| A reason goes while the fact stays: "every caller passes a power of two" became "for example powers of two" | The auditors' list A; the clause goes back as a quotation |
| A new number is wrong, whoever wrote it | Every new number is listed with its check, and the auditors do the arithmetic again |
| A sentence is taken out by one reader and put back by the next, for ever | The settled list |
| The comments inside tests stay in the old manner beside rewritten text | The code of a test is code. Its comments are comments, and the role files say so |
| A comment argues with code that is gone, or tells how it used to be | The auditors' list C. It mostly comes in with a mend of the code |
| The commit goes through though the gate did not run | The gate and the commit are one command, joined by `&&` |
| A documented length that the loop behind it cannot reach | Readers work a longest and a shortest input through the loops and their limits |

## Measuring this skill

[evals/replay-maths](evals/replay-maths/case.yaml) does `src/std/maths` again from the revision before it was first
done, and holds the result against [what is known of that folder](evals/replay-maths/key.md). Run it after a change
to this skill, and add to the key whatever a later folder teaches.
