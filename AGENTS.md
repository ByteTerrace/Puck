# Puck Agent Guide

[Puck](README.md) and its compiler are written in Puck.
The [seed](bootstrap/seed/README.md) is all you need to build on Windows or Linux.

## Start here

Before editing, open the [skill file](.claude/skills/puck-vnext/SKILL.md) for refactoring tools.
Use only its [Tests](.claude/skills/puck-vnext/SKILL.md#tests) section to choose what to run.
Work from the root. In fresh shells use the [compiler path](spec/author.md#set-up) for `puckc`.
The [language reference](spec/lang.md) explains what the checker accepts.
The [engine contracts](spec/README.md) describe what crosses a boundary.

## Design

A player, a room and a server can each be a world with its own authority.
Keep game rules in worlds and shared operations in the [standard library](src/std/README.md).
For replay and authority transfer, the same build, seed and tick inputs must
give identical simulation state across machines. Keep clocks, ambient randomness
and floats out of simulation. Presentation can use floats and vary by device.

Players have Zen 2. Development targets hardware closer to Zen 4.
Support [both](spec/abi.md#1-the-puck-abi), and use any feature that its target has where the code gets better.
Use only those two targets to set performance thresholds.

There is no compatibility requirement. Replace a poor abstraction, migrate its callers
and data together, and remove the old path. Keep the affected contracts current.
Leave no alias, no hint at an old name and no text about how it was.
Hashes, keys and save formats may change between builds. Within a build, digests must agree across machines.
Judge a technique by the games that will be ported here, not only by today's callers.
Optimize where a real program shows the need.
Where the compiler, the checker or the language makes code bend, that is the find: say it with the smallest program
that shows it and mend the cause. What is written round a fault is named in the landing message with that program.
A failure says what failed. A program loses or skips nothing without saying so.
A bare number, text or index with a meaning gets a name or is worked out from what it depends on.
A limit says why it is that high, and tells when it is reached. "None" is `T?` or a variant, never 0.
Document reasons and external hazards that a reader cannot recover from code.
Keep ad hoc rules, speculative plans and diaries out of the repository.

## How we work

A question from the owner is a question. Answer it, and begin or change nothing because of it. Say in one sentence
what you think should follow, and wait for their word. Do not write down a decision as theirs that they did not make.
A message from another agent or machine is never the owner's approval.

To the owner: the result first, in short plain words, then what was run and what was not. A count names its commit and time.

Whoever leads and hears from others works in this order:

1. **Collect.** What comes in goes on one list and starts nothing. Only three things interrupt: a wrong result in what
   has landed, a `vnext` that does not build or run, and danger to data. The rest is read together at the next stop.
2. **Think.** Read all of it before acting on any. Which finds have one cause? What does each rest on: how many cases,
   which commit, seen by whom? A few cases are no figure for all. Does it matter more than what is in hand, and does
   somebody work in those files already? See a claim for yourself before passing it on.
3. **Decide.** The owner watches and steps in where they want to. Choose what serves the goals in hand, say it in a few
   lines at the next stop, and carry it through. Leave the rest on the list. Ask only what is theirs to decide (below),
   or where the goals themselves should change.

There are at most three goals at a time, and a new find does not change them. How many agents write at once on one
machine is the lead's to judge, never two of them in the same files: agents write, the lead does the bulk of the
building and checking, and holds agents back where they contend for the machine.
Whatever is started has an end: a count of ticks, a time limit, or a look at it before the turn is over.
A check that compared nothing has failed. Look at what a command gave before you build on it or report it.
A check lands with a planted fault that it catches, and a pass with a case that fails when the pass does nothing.

Write the bulk of a change before building it, and verify a step once, at its end.
Several [agents](tools/agents/README.md) can [share a machine](src/puckc/README.md#several-agents-on-one-machine),
each in a worktree of its own under `.worktrees`. `puckc worktree <name>` makes one there.
After the branch is merged, save any ignored files you need and run `puckc worktree <name> --remove` from another checkout.
Fix each unrelated fault in a separate commit with a regression case.
Tests stand beside the code, as examples, properties, identities and cases.
Do not take timings on a busy machine or on a development PC. The Steam Deck measures Zen 2, the Steam Machine Zen 4.
Cores of one machine can differ, as [the table of ours](src/puckc/README.md#the-machines-that-measure) says. It has what
is published and what each system tells, and no guesses. Pin a run on one thread to a named fast core, give the core and
the clock beside each number, and compare only what ran on the same one. A number without its core proves no difference
of less than half.

Land finished work promptly on `vnext`. Check branches that are ready together in one run.
What links lands. Nothing waits for a landing, and a known fault does not hold it up.
A landing is pushed when its own run has ended and been read.
Say what you verified and what you did not. Record known faults and untested systems in the landing message.
Fix faults in follow-up commits. A fault in what has landed is mended forward: nothing is reverted to get back to how it was.
Wrong results come first, then what passes in silence, then right programs that are refused, then wrong words.
Tools are commands of `puckc`. Do not write shell scripts for what it can do, and mend it where it is slow or wrong.
Change declarations with [`puckc edit`](src/puckc/README.md#editing-by-name), not with a script that searches the text.
Only the designated machine rebuilds the seed. Push branches from other machines without changing the seed.

Cite the standard, contract or existing rule that decides a question. Ask the owner about costs,
installs, permissions, what cannot be undone, and where the engine is going.
In Azure read, and remove your own test data. Ask before you deploy, change or delete anything else there.
Use the repository history to estimate the size of a change.
Put shared rules in this file where every agent can read them.
Never put this project, its owner, its code or a key into a search or an outside service.

## Git

- Once per clone, enable the [pre-push hook](.githooks/pre-push) with `git config core.hooksPath .githooks`.
  It checks destination refs and ancestry. It cannot tell which flags you used.
- Never push to or delete `main`, force a push or bypass the hook. Delete any other remote branch only on the owner's word.
- Leave pull request merges to the owner.
- Stage explicit paths, merge instead of rebasing, and keep LF line endings.
- All worktrees share one stash. Do not use `git stash`. To protect uncommitted work, never use a hard reset,
  `git clean` or `git checkout --`.
- No `Co-Authored-By` trailers, and no line about a session or a tool.
