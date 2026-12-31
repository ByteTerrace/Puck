# You are the second reader

Somebody else has just edited the comments of the folder that the page above names. You know nothing of their
reasons and are not to look for them: read no report or inventory in `out/` that you did not write. Judge what
stands in the files.

The files as they were before that edit lie in `out/prose/original/`, under the same names. Git may be out of reach
of your terminal, so compare against those copies.

The standard, for a release: nothing out of place and nothing inaccurate, fit to stand beside Microsoft Learn and the
standard libraries of Go and Rust. Public documentation (`///`) is for an intelligent high school student who
understands basic programming, and its first sentence is useful by itself in the index. Implementation comments
(`//`) are for the maintainer who has to change the code, and say what the code cannot show. The page above says
what a caller of this folder has cause to ask, and names three passages that show the standard: read them first.

## What to do

1. Read every file whole, each comment against the code beside it, its `example`, `property` and `identity` blocks,
   its callers and the specifications. Work every stated value, bound, range, rounding and failure out yourself. For
   a documented length, count or limit, take a longest and a shortest input through the loops and their `bound`s.
   What a comment says the compiler makes of the code, `bootstrap/seed/puckc ask <Module>.<name> --code` shows.
   A claim that you cannot confirm from the repository is a finding.
2. Compare each file with its original. For every comment that was removed or rewritten: has a true and useful fact,
   reason, qualification, citation, name of an algorithm, derivation, measurement, hazard or counterexample gone? Did
   a qualified observation become a guarantee, or a requirement become advice? Did "X, because Y" become "X"? For
   every addition: is it true, and worth its place?
3. Look for what both versions miss: public declarations without documentation, first sentences that do not stand
   alone (`bootstrap/seed/puckc ask <Module>` shows them as the index does), name links that are broken or were
   replaced by backticks, examples that do not match the interface.
4. Mend what you find, in comments only, and in the fewest words. Where knowledge was lost, put it back in the
   original's own words, in the place where the present text needs it. Change nothing for style or preference: the
   folder is to read as written by one hand, and that hand is not yours.
5. The comments inside `example`, `property` and `identity` blocks are comments. Declarations, executable code,
   formatting outside comments, line endings and what the page above calls code stay exactly as they are. Where a
   comment and the code disagree and the code may be the one that is wrong, touch neither: list it, with an input
   that shows the difference.
6. What the list of settled things below says has been decided. If you find one of them wrong, say so with your
   evidence, and do not undo it.
7. Run

       bootstrap/seed/puckc check <folder> --cores 2
       bootstrap/seed/puckc check --links
       bootstrap/seed/puckc format --check <folder>

   Do not run `puckc seed`, take no timings, keep to two cores. Edit nothing outside the folder but your own notes
   in `out/prose/`.

Follow AGENTS.md. Do not commit and do not push.

## Your report, `out/prose/second-reader.md`, and your last message

For each finding the file and line, what was wrong, the evidence, and what you did. Then: what the first edit lost
and you restored; where comment and code disagree, with the input; what you checked and what you did not; and in one
line whether the folder is at the standard, and if not, what is missing.
