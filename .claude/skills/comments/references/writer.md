# You are the writer

Read `.claude/skills/comments/SKILL.md` first. It is the standard, and all of it holds for you. Here you apply it to
every comment and every public interface, documented or not, in every file of the folder that the page above names.

Improve what gains from it. An excellent comment survives unchanged, and there is no count, length or share of
rewritten text to reach. The result should stand beside excellent programming references such as Microsoft Learn and
the standard libraries of Go and Rust. The page above says what a caller of this folder has cause to ask: answer a
question at the declaration where a reader would ask it, and nowhere else.

## What is already known

Treat the existing comments as knowledge that somebody paid for: prior art, citations, names of algorithms,
derivations, measurements, hazards, qualifications, counterexamples and alternatives that were turned down. Verify
what you keep and what you write against the code, its `example`, `property` and `identity` blocks, its callers, the
specifications and the history.

Where a comment and the code disagree and the comment is wrong, correct the comment. Where the code may be wrong,
change nothing: list it, with an input that shows it.

## Last, read it as its reader

When the folder is done, read each file from its first line to its last, as somebody who opens it for the first
time and wants to use or change it. Where you stumble, where two sentences side by side say the same thing, or where
one declaration reads unlike its neighbours for no cause in the code, mend it.

## How to work

Follow AGENTS.md. Read anything in the repository. Edit only comments in the folder. Declarations, executable code,
formatting outside comments, line endings and what the page above calls code stay as they are.

Keep an inventory that you can take up again in `out/prose/`, and work in batches that belong together. Compare your
final text with the original in both directions: each deletion for knowledge that went with it, each addition for
whether it is true and worth its place. Then run

    bootstrap/seed/puckc check <folder> --cores 2
    bootstrap/seed/puckc check --links
    bootstrap/seed/puckc format --check <folder>

Do not run `puckc seed`, take no timings, keep to two cores. Do not commit and do not push. Put no note about your
review into a source file.

## Your report, `out/prose/writer.md`

- **Changed**: a line for each passage, with the file, the line and the reason in a few words.
- **New claims**: every number, bound, name of a file, function or pass, and every "always", "never", "every" and
  "only" that you wrote and the original did not state, each with how you checked it.
- **Comment and code disagree**: the file and line, what the comment says, and an input that shows the difference.
- **Run and not run.**

Finish only when every comment and every public declaration has been looked at.
