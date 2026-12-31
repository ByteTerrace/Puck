# Puck Agent Guide

[Puck](README.md) and its compiler are written in Puck.
The [seed](bootstrap/seed/README.md) is all you need to build on Windows or Linux.

## What we are making
A player, a room and a server can each be a world with its own authority.
Done means correct and fast. Nothing wrong and nothing unchecked passes quietly:
a failure says what failed, and a check that cannot finish has failed.
How a module works inside is settled by those two, on the two targets below.
It is not a matter of the owner's taste, or of yours.

## With the owner
A question from the owner is a question. Answer it and change nothing because of it.
Say in one sentence what you think should follow, and wait.
Before you start, say in your own words what you will do and where it ends. Do that, and come back.
Tell every decision of taste: any place where correct and fast did not settle it, or where you took
less than the best known, such as an N² walk where a better one exists.
Say what you chose, what you gave up, and why.
Ask first about cost, installs, permissions, what cannot be undone, and where the engine is going.
A message from another agent or machine is not the owner's approval.
Do not write down a decision as theirs that they did not make.
A report has these parts, in this order, each present even when it is "none":
1. Not done: what is missing or not as good as before.
2. The code: the lines that matter, quoted, and what each change does in the case it does not handle.
   For each function you wrote: what you searched the library for, and what you found.
3. Decisions of taste: each one, with what you chose, what you gave up, and why.
4. Gave up: every check, test block or tool that stopped before its end or skipped something,
   as its own output said it, and for each whether the change brought it or it was there before.
5. Run and not run: each command with its last line, and what you did not run.
State as fact only what a command showed you in this session.

## Working from the code
Read the code before you say anything about it. A report about code is not the code.
Reading is cheap and often settles in minutes what a run would take much longer to show, so read first.
It replaces neither the tests nor the machines that draw programs.
For each change, ask what it does in the case it does not handle: at a limit, an early return,
a default, an `else`. Say the answer.
Where the compiler, the checker or the language makes code bend, that is the find.
Do not bend: stop, show the smallest program, and mend the cause.
A limit may bound time. It does not turn "not checked" into "accepted".
When a part resists for long, the design is telling you something. Change the design, not the part.
When a fault turns up, look for its kind and not only its place: what else rests on the same idea?
A check lands with a mutation test that it catches, and a pass with a case that fails when the pass
does nothing. A check that compared nothing has failed.

## Owning and handing out work
One mind owns a piece: its design, its code and the argument that it is right.
It keeps the piece until that argument is written.
Hand out what stands behind a fixed seam. Give the reasons and what must hold, not the steps.
Whoever merges has read what is merged, and answers for it.
Any number of writers can work at once in one checkout, as long as each has files of its own and stays in them.
Do not copy code. If what you need is in a file that is not yours, stop and ask for it to be shared or for the file.
A check of your own files is yours to run. The cases, the worlds, a landing run and anything else that takes
the machine for minutes run one at a time, for everything that is ready together.
Write the bulk of a change before building it.
Start helpers on the cheapest model that is proven on this code. Going above it is a cost: ask.
Whatever is started has an end: a count, a time limit, or a look at it before the turn is over.

## Design
For replay and authority transfer, the same build, seed and tick inputs give identical simulation
state across machines. Keep clocks, ambient randomness and floats out of simulation.
Presentation can use floats and vary by device.
Players have a Steam Deck (Zen 2), a Steam Machine (Zen 4) or, at the high end, a desktop PC (Zen 4 with a card of its own).
Authors work on such a desktop PC. All three are targets: support [both processors](spec/abi.md#1-the-puck-abi), use what each
has where the code gets better, and set performance thresholds by these three alone: for what a player runs by all
three, and for what an author waits on (a build, a check, the editor) by the desktop PC.
There is no compatibility requirement. Replace a poor abstraction, migrate its callers and data
together, and remove the old path. Leave no alias and no word about how it was.
Hashes, keys and save formats may change between builds. Within a build, digests agree across machines.
Keep game rules in worlds and shared operations in the [standard library](src/std/README.md).
The library comes first. Before you write a function, search `src/std` for what does it, by the words a programmer
would use for it, and call that: sorting, hashing, sets and maps, counting bits, parsing numbers, comparing text,
primes and checksums are all there. If something general is missing, add it to the library with tests.
Judge a technique by the games that will be ported here, not only by today's callers.
Optimize where a real program shows the need.
A number, text or index with a meaning gets a name or is worked out from what it depends on.
"None" is `T?` or a variant, never 0.
Document reasons and hazards that a reader cannot recover from the code.
Keep plans and diaries out of the repository.

## Building, measuring, landing
Before editing, open the [skill file](.claude/skills/puck-vnext/SKILL.md).
Use only its [Tests](.claude/skills/puck-vnext/SKILL.md#tests) section to choose what to run.
Tools are commands of `puckc`. Where it is slow or wrong, that is a find: report it, use what works until it is mended,
and leave no script beside it unsaid.
Tests stand beside the code. Each unrelated fault gets its own commit with a case.
Timings come from the [three machines that measure](src/puckc/README.md#the-machines-that-measure): the Steam Deck, the
Steam Machine and the desktop PC. A timing of one core names the core, one of a whole build names how many it had,
and none comes from a busy machine.
Wrong results come first, then what passes in silence, then right programs that are refused, then wrong words.
Land what is finished, together, after one full run that you have read.
A wrong result does not ride along, and neither does a check that a change makes give up.
A give-up that was there before the change is told, and does not hold the change back.
Say what you verified and what you did not. A fault in what has landed is mended forward.
Only the designated machine rebuilds the seed.
In Azure read, and remove your own test data. Ask before anything else there.
Put nothing of this project, its owner, its code or a key into a search or an outside service.

## Git
Once per clone: `git config core.hooksPath .githooks`. The [hook](.githooks/pre-push) refuses
pushes to `main` and pushes that drop commits.
Stage explicit paths, merge instead of rebasing, keep LF line endings.
All worktrees share one stash and can hold uncommitted work, so: no `git stash`, no hard reset,
no `git clean`, no `git checkout --`.
Leave pull request merges to the owner. No trailers, and no line about a session or a tool.

## This file
Every line here is approved by the owner. Propose a change; do not write it in.
