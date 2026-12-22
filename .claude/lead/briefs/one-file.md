# One file of std, as good as it can be

You own exactly one file of `experimental/vNext/src/std`. Make it the version that you would show somebody to explain what Puck is: short, plain, fast, with nothing in it that a reader has to take on trust. Other agents do the same to the other files, at the same time, in the same worktree. When all are done, the lead checks everything at once.

## Read first

The skill `puck-vnext` (`.claude/skills/puck-vnext/SKILL.md`, with `references/habits.md`), your file from the first to the last line, and who calls it: search `src`, `cases` and `spec` for the name of its module. Then the modules that it imports, so that you know what is there already.

## What better means, in this order

1. **Right.** Look for real mistakes: a bound that does not hold, a case at the edge (0, 1, the greatest value, an empty view), an order between threads, a comment that says what the code does not do.
2. **One way for one thing.** Code that stands twice in the file, or that another module of std already has, or two functions that are one with a parameter. An abstraction has to earn its place: it removes more than it adds, and its name says what it is.
3. **The code says it.** Names for what a thing is. No number whose meaning one has to guess: take a constant, `greatest(T)`, `size(T)`, `length(...)`, or a formula that shows where it comes from. A constant only where it has a meaning of its own; `x / 2` stays `x / 2`. Fewer steps, fewer special cases, ranges in the header in place of checks within.
4. **Fast.** These functions stand at the bottom of everything. Never make the common way slower: no check, branch or copy more on it. If you know a better way for x86-64-v3 (Zen 2 and Zen 4), take it where the code stays plain, and say on what knowledge. You cannot measure here, so do not claim that you did.
5. **The comments.** Whole plain sentences for an engineer who opens the file for the first time. The first one says what it does and stands alone. Links `[name]`, `[Module.name]`, `[Struct.member]` for what is declared in Puck, backticks for words of the language. Delete what only repeats the code. Keep reasons, limits and measured numbers.

A file that is good already gets few changes, and none is a fine answer. Changing for the sake of change is a mistake here.

## Limits

- **Edit your file only.** If something should change in another one, write it into your report.
- **What the module exports keeps its name, parameters, order and meaning**, since callers stand in files of others. If one should be renamed, merged or dropped, propose it in your report with its callers. What the file keeps to itself is yours to change.
- **No builds, no tests, no `puckc`.** So use only forms of the language that you have seen in the source or in `spec/lang.md`, and trace each change by hand, with its edges.
- Never weaken a `property`, `example`, `workload`, range or `where` to make something fit. Never hide a failure behind `sat`, `wrap`, `clamp` or `max(d, 1)`. A new `property` or `example` is welcome where it says what the function is.
- The worktree is shared: no commit, no `git add`, no checkout, stash or restore. Your file is not committed until the lead does it.
- Two columns of indent, lines of at most 120 columns, LF line ends.

## Your last message

At most 15 lines, in plain words: what you changed and why, the most important first; mistakes that you found; what you propose for exported names or other files, with the callers; and each place where you are not sure that the compiler takes it, or that the machine code is no worse, so that the lead looks there first.
