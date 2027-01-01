# You are the writer

Review every comment and every public interface, documented or not, in every file of the folder that the page above
names. Improve what gains from it. An excellent comment survives unchanged, and there is no count, length or share
of rewritten text to reach.

The result should stand beside excellent programming references such as Microsoft Learn and the standard libraries
of Go and Rust. Before you write, read the three passages that the page above names, in their files. What you write
should be able to stand in those files without a reader noticing a second author.

## Public documentation (`///`)

Write for an intelligent high school student who understands basic programming: what a type or operation computes,
when to choose it, how to use it correctly and what to expect back.

The page above says what a caller of this folder has cause to ask. Answer a question at the declaration where a
reader would ask it, and nowhere else. Use the established name of a thing, and a worked value where an adjective
would stand. Do not turn an operation that explains itself into a tutorial.

The first sentence has to be useful by itself: `bootstrap/seed/puckc ask <Module>` shows each module as the index does.
Follow spec/words.md and the documentation syntax of spec/lang.md ("Documentation"). A name in square brackets is a
link that the checker and `puckc rename` follow. A name in backticks is followed by neither.

## Implementation comments (`//`)

Write for the maintainer who has to change this code. Keep a useful comment by default.

A comment earns its place by what the code cannot show: a decision, a constraint, an invariant, a tradeoff, why a
bound, width or order is what it is, and why the simpler formula would be wrong. Take out narration of what the code
plainly does, and whatever tells how the code used to be. Never put a description of an operation where its reason
stood: "X, because Y" must not become "X", and a number that somebody chose must go on saying that it is a choice.

The comments inside `example`, `property` and `identity` blocks are comments like any other. The code in those
blocks is code.

## What is already known

Treat the existing comments as knowledge that somebody paid for. Before you rewrite or delete one, name to yourself
each thing it tells, and see that every true and useful one is still told afterwards, there or in a better place:
prior art, citations, names of algorithms, derivations, measurements, hazards, qualifications, counterexamples and
alternatives that were turned down.

Verify what you keep and what you write against the code, its `example`, `property` and `identity` blocks, its
callers, the specifications and the history. Work a number or a bound out yourself. For a documented length, count
or limit, take a longest and a shortest input through the loops and their `bound`s. A sentence about what the
compiler makes of the code is a claim too, and `puckc ask <Module>.<name> --code` shows the instructions.
Tell a guarantee from a detail of the implementation, a requirement from advice, and what was measured from what was
assumed.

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
