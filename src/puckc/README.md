# puckc

`puckc help` lists the commands. Each has a module here. The compiler itself is in
[src/compiler](../compiler/sessions.puck). See [language rules](../../spec/lang.md),
[programs checked as cases](../../cases/README.md), [product keys](../../spec/plan.md#1-products-and-their-keys)
and the [seed](../../bootstrap/seed/README.md), with which a checkout begins.

In the seed this program is `puckc-tools`, and `puckc` is that of the [new compiler](../compiler/anew/whole/commanding.puck),
which does `check`, `link`, `build`, `compose`, `run`, `states` and `explain` itself. It [hands on](../compiler/anew/whole/forwarding.puck)
all other commands, and each of these with an option that it does not have yet.

If the checker stops with neither code nor a message, the command ends with
`CHK01` and the place. That is a fault of puckc, not of the program. Leave gaps in
the checker in [Reasons](../compiler/checker/reasons.puck).

`check --each` gives its files to [processes of puckc itself](each.puck), one for each core
or as many as `--cores` says. A fault that ends puckc on one file so ends one of these:
that file fails with the code of the process and the line of the fault, the others are
checked, and the command ends with 1. [Cases](../../cases/README.md#how-they-run) shows
what that looks like.
[Trials](../../tests/checktrials/checktrials.puck) start a `puckc`, end one of these processes and read what the run
says, and they edit a program whose blocks passed to see that what is kept notices it. They also have
[`profile`](#where-the-time-goes) name the hot line of a program that is known. Link and run them after a change of one of
these.

`puckc links` follows the links of the documents and of the comments in sources, and ends with 1 if one leads to no file
or to no heading. Run it after a heading or a file gets another name. Without a path it takes the checkout, but for
`out` and what is hidden.

The compiler itself runs at ISA 1. Before starting a command it checks that baseline
and names the first missing feature on stderr.

On a machine missing ISA 2 or x86 SHA instructions, `check`, `check --each`,
`states`, `hashes` and `seed` report it in one line. With `--json` the
line goes to stderr to keep the JSON intact. A test that can
reach a SHA instruction runs in the interpreter alone without SHA-NI.
Counts are blocks for checks, worlds for states and compared products for
hashes and seed. Building both targets does not run them.

To plant in one module, give its file. For example, `puckc plant src/std/memory/heaps.puck`
selects `Heaps`. Adding `--only Heaps` is refused because no function or constant
to plant in has that name.

When a module fails, it shows nothing to those that import or name it. They are still checked: what is wrong by itself
is told, and what only follows from the missing module is passed over.
An ordinary check stops at the first fault of an item. Only a failed item is checked
again to write messages while its names and proofs are available. Keep the words and
edits together by subject, as in [TellRanges](../compiler/checker/tell_ranges.puck).

[Files](../compiler/files.puck) owns one arena per source. Preorder makes each subtree
a contiguous interval. Index side tables by the same node numbers.
Keep the assembler, decoder and listing on the same [instruction table](../compiler/instructions.puck).

## Memory that is given back

`PUCK_MEMORY=1` tells what the [memory](memorymap.puck) of a command holds after each phase.

The checker refuses a view that is used after its memory was [given back](../../spec/lang.md#functions-that-give-memory-back),
where it can trace it. A read that it cannot trace, such as one through an address, is often silent, since another
arena gets the same addresses. After a change that gives memory back earlier, run the commands that it
serves with `PUCK_GUARD=1`. Then [arenas](../std/memory/arenas.puck) never hand out the addresses of a closed arena
again, and what lies above a reset mark cannot be read until it is taken again. A stale read or write ends the command
with a fault at its instruction. The ranges that a [reserve](../std/memory/reserves.puck) gives its long lists are
arenas too, and so is the room that a pass over a program empties for each function, so both are covered. Two cases
stay silent: a read of an arena that was reset and has filled the same page since, and a read of the small block that
a list in a reserve left behind when it first became long, which stays until the reserve is reset.

## Addresses that are reserved

An arena reserves addresses and commits pages of them as it fills. It begins with a small range and goes on in further
ones, each at least twice as long as the last, so what it reserves stays in proportion to what it holds. Choose the
first range for what is usual and not for the most there can be.

A process reserves at most 1 TiB at once, all its ranges together and [on every machine](../std/memory/pages.puck). A
command that asks for more is refused like one without memory. It says what held the addresses, and fails in any case.

`PUCK_MEMORY=1` tells at the end of each command how much was reserved at the highest, and each phase says who
reserves it. With `PUCK_GUARD=1` the addresses that closed arenas have used count too, since nobody gets them again.
Arenas begin with 1 MiB at most there.

A command over many programs lets each go ([`Symbols.let_go`](../compiler/symbols.puck)) once its pages have what they
need. Keep what a later step reads as text or numbers of its own, not as a view into a session.

## Several agents on one machine

Give each agent a worktree of its own. Run `puckc worktree shapes` in any checkout. It prints the path of
`.worktrees/shapes` under the main checkout. A new branch starts at the calling worktree's HEAD. An existing
branch keeps its commits and must be free. Use its exact spelling even on Windows.

A name has up to 100 ASCII characters. Separate parts with `/`. Start each part with a letter, digit or underscore.
Dots and hyphens may follow. Avoid consecutive dots, a final dot, a `.lock` suffix and Windows device names.
`HEAD` and `remove` are reserved. Keep the checkout path short enough for Git's private directory under
`.git/worktrees` as well as the worktree itself.

From another checkout, `puckc worktree remove shapes` removes the worktree and keeps its branch. Git refuses
tracked changes and untracked files, but **ignored files go with the worktree**.

Claude Code calls `puckc worktree --hook` through its [settings](../../.claude/settings.json). It sends the name
to create or the absolute path to remove on standard input. In the Codex app choose Settings > Worktrees >
Worktree root to put managed worktrees in the same folder. Antigravity keeps its own managed worktrees inside its
app data directory with no setting to change that root, so create a worktree with `puckc worktree` and open it in
Local mode.

Give all of them one build cache, outside the worktrees: `PUCK_CACHE_AT=<dir>`, or `--cache-at <dir>` for one command. A build then takes what another tree made of the same sources, and after an
edit checks and makes only what differs. Commands have to run from the root of their worktree, since the paths of the
sources as they are named from there are part of what is compared. Any number of commands can use the folder at once.
Only what `reference` caches is of one tree, and `seed`, `hashes` and `times` take nothing from there.

A command works on one thread for each core of the machine, or on as many as `--cores` says, up to all threads of the
processor: with twice as many as there are cores each core has two. It checks
modules [at the same time](../compiler/sessions.puck), each once all that it needs is checked, and settles their lines
with `=>` side by side. `check` also [tries their blocks](../compiler/trial_crews.puck) that way. Each thread more
takes memory for the modules that are under way: linking the compiler takes about 410 MB on one core, 540 MB on four
and 710 MB on eight, and a check of the library with an empty cache 110, 230 and 380 MB. A check of the compiler with
all its blocks takes 0.7, 1.1 and 1.5 GB, and with `--web` 1.1, 1.9 and 2.6 GB. So give each of several agents its
share of the cores with `PUCK_CORES=4`, or `--cores 4` for one command. `check --each` keeps all its cores at work all
the time: it has a process for each, and over the cases of this checkout one of them held 120 MB at most. The ticks of
`run` take every core that they get. What comes out is the same with any number.

No build takes anything away from the cache. It grows by what each edit makes anew: some megabytes for most, more than
a hundred for one that changes what a module shows to most others, and some two hundred for each compiler. Whatever is
taken away is only made again, so any file can go at any time, also while others build. `puckc cache` tells what is
there, by the compiler that made it and by the day it was taken last. `puckc cache --older 3 --remove` takes away what
nobody took for three days, and drafts older than an hour, which a command that was ended left. A command notes that
it takes a file at most every six hours, in the time at which the file was written.

## What a program uses

`puckc ask` can list a module from syntax alone. For a
specific declaration it narrows the check to potential uses and their
dependencies. A lookup cannot certify the whole program.

Of an enum it also lists each `match` whose `else` takes some of the variants, and how
many. Of a variant it lists those whose `else` takes that one, which no name there shows.

`puckc reference src/std worlds` lists the modules in `out/reference/index.md`.
[Referring](referring.puck) puts each name in `names.md` and groups functions by
input and result in `types.md`. A count there is the most parameters of that type
in one call, even when several versions take it.

The Steam Deck column names the version that `ask --code` takes by default.
Open the comparison under the function for the times and machine code of
each version the compiler lists. An open type uses `u32` as an example.
In both listings, offsets are hexadecimal. Latency counts cycles to the first
result. Instructions can overlap, so adding the column does not give the time
of the statement.

Read `uses` counts as statement executions. A hoisted expression still counts
on each loop iteration. Short-circuited operands can count even when skipped.

Number counts group equal values. Name counts keep distinct constants apart.
An instruction annotation matches a value among constants the function or
its callees read. It cannot establish which constant supplied the bits.
Behind the instructions stand the tables of its jumps, with the place for each number instead of the distance.

`puckc find` matches the left side of a [rule](../std/maths/operatorrules.puck)
before inlining. Repeated letters match equal values. `a`–`k` match only
constants. It allows commutation but does no algebraic simplification.

## What a function is like

In `puckc facts`, `same` compares code and `alike` ignores numeric differences.
`in its callers` means the estimate treats an inlined function as a separate
call. `--sizes` skips timings and run counts, so it can miss functions
that appear only in callers.

Compiler and node estimates reuse one time for calls with the same arguments
across callers. The build cache keeps estimates until the function or a
callee changes. See [how to read estimates](../../spec/budget.md#reading-an-estimate).

## The price board

`puckc prices` makes [spec/prices.txt](../../spec/prices.txt) anew and says which lines rose and which fell by more
than `--by` percent (1), the most first, with how many they are. `puckc prices --between <older> <newer>` says the
same of two files, such as those that `git show <commit>:spec/prices.txt` gives. Take the count from there. Two lines
are compared with 100 elements: `4.40 + 1.20 each` and `10.1 + 1.14 each` take the same.

Each module says on the error output when it is done, with its lines and how many instructions the price model ran for
them. That number is the same on every computer. A question that runs a billion of them is given up: then the board names
the line that has no price, and `--keep` keeps nothing.

`each` is one element of what the caller gives, such as a byte of a text, also where a turn of the loop takes several:
the model finds how many by what the loop counts and what it compares that with. Then the mark says so: `guess by 64`
is a loop of 64 elements a turn, the most of any in the function. Its time comes from 25,600 elements and more, since a
hundred would be two turns, so what stands before the `+` also has the turns for the elements that are left over. Where
a loop has several ends, as one that writes to another view than it reads, the last test in it counts. Where the code
does not say how many elements a turn takes, `each` is a turn, and the mark is `turn`.

Each line has four fields and what the counts were, with two blanks or more between them: the name, the usual time, the
longest one, and a mark. The mark is `-` where the usual time was counted, by a `workload`, by the worlds or by the code
itself. `guess` stands where a loop that nobody counted got 100 elements, 10 turns or its limit, also in a function that
is called, `turn` where that is so and nobody knows how many elements a turn takes, and `depth` where a function calls
itself as often as nobody knows. `/guess` behind any of them says that the longest time has such a loop. Marked times
that rose or fell are listed behind the others and counted by themselves.

Lines whose `each` is not the same thing are not compared. They stand last, in a list of their own without a percentage:
those with the mark `turn`, and those that take several elements a turn where the other board is from the time when
`each` was a turn, which its first lines say. A board without the fourth field can still be compared: there a time by
turns or elements with nothing behind it counts as a guess.

A function that has no code of its own has no line, such as one that stands only for what the compiler puts in its
place.

A function with a `workload` has no line without one, but for its versions for other types whose time the code says. The
lines `by the worlds` come from the worlds that the command plays: each function of the library that one called is priced
by the calls, branches and turns of that run, and of several worlds it is the mean over all calls.

A line can move though its code is not slower:

- A loop that takes more elements a turn than it did leaves more of them over. The time before the `+` rises with that,
  and `each` falls. Only a `workload` says what a short input costs.
- A loop that never settles goes on at the mean of a few thousand instructions. That is within about 2 %. Loops within
  others, and those that settle in one of several rhythms, can differ by up to a tenth.
- A function without a `workload` has the time of its dearer way. Where a choice becomes a jump, the ways are priced
  apart, and the cheaper one does not show.
- The plain functions of a module share a program. A function that another one calls too can go into its callers or
  stay apart by what else the module has.
- A line for `by the worlds` and one for `usual` also follow what the worlds do and the cases of the block.

### One decision at a time

`puckc prices --weave --each` lists what [the inliner](../compiler/inliner.puck) decided for each `workload`, one line
for all calls of one function in another ([Weavings](../compiler/weavings.puck)): where its limits have them, which
limit that was, and what the model says of the block with these calls inside and with them apart. `--opposed` leaves the
decisions that the model has elsewhere, by more than `--by` percent (25) of the cheaper side and more than a cycle.
`--json` gives JSON Lines, which `puckc measure --decisions <file>` times both ways.

All other calls stay where the limits have them. A call that is to stay does so in every copy of its caller, and what a
function brings along that goes in is left to the limits. The program is that of one block, so a function is called
from fewer places than in a large one, and `once` and `growth` let more in there. The bytes are those of that program: a
large one has a copy for each caller. A decision has no price where the block has none, and one that the code itself
asks for (`kept`, `recursive`, `buffers`, `wide`) has one side. A block runs as many of its cases as take a million
steps together, and at least 16, so its price can differ a little from the board's. `--longest` finds the longest times
too, which takes as long as all else.

The list is of the limits alone. In a program the model then [puts more
in](../../spec/plan.md#functions-inside-of-others), which every other price and `measure` have too, but not `measure`
with `--inside`, `--apart` or `--decisions`. With `--cache-report` a `link` and a `build` say how many calls the
limits left, how many of these were weighed, how many are worth a copy and how many got one, and how many nobody asked
about.

## Measuring

`puckc measure` times the call of a [`workload`](../../spec/lang.md#what-a-function-usually-gets) on the processor
that it runs on, beside what the [price model](../compiler/costs.puck) says of the same machine code. Name
`Module.function` for its blocks, a module or a path for all of theirs. `--against Module.other` times the same
calls of a second function of that module, and `--lines` the two sides of each line with `=>` behind what is named,
with inputs that meet its condition.

[spec/shapes.puck](../../spec/shapes.puck) has shapes of code that show what the model has of what goes on between
instructions, for any processor: `puckc measure Shapes spec/shapes.puck`.
[spec/emulated.puck](../../spec/emulated.puck) has the loop of an emulator with 256 instructions.
[spec/guestloops.puck](../../spec/guestloops.puck) has one whose program comes again after 8 to 2,048 instructions, to see
up to which length a processor learns where a jump through a table goes, and one that goes through many short loops.
[spec/signedloops.puck](../../spec/signedloops.puck) has loops over numbers with a sign, each with short lengths and with
long ones, to time what several turns at once make of them.
[spec/reversals.puck](../../spec/reversals.puck) has the same for rows that are turned around.
[spec/lanes.puck](../../spec/lanes.puck) has loads and stores through a mask beside what the mask leaves out, and last turns
that wait for their mask.
[spec/recorded.puck](../../spec/recorded.puck) replays the lengths that puckc itself calls `Lists.push_all`,
`Supplies.push_all` and `Views.fill` with, 1,024 in a row in the order of a run over `src/std`. The cases of a block are
taken in a new order, so a drawn length is guessed wrong far more often than in a program, where every second call has
the length of the one before. The lengths came from a compiler whose three functions also wrote theirs down.

[Probes](../compiler/probes.puck) puts each function into two loops. In one no call waits for another, and nothing
reads what a call gives: it is in its registers. In the other each call waits for the answer of the one before. The
cases are those of the block, drawn once and taken in a new order in every pass, since a processor learns jumps
that come again. Their records are written and read once before each loop, and are no more than the first cache holds
where 64 of them fit into it. A function over long arrays finds these in the second cache, and the price of the model
has them in the first. `--near` gives each loop as few calls as it takes for their records to stay in the first one, and
adds up as many loops for a sample; a call that reads more than half of it alone still leaves it. The command says how
much a loop goes through. The setup of the block is no part of a call. The buffers of a case lie behind its numbers, and
a call finds them as the block left them.

A sample is a loop of n calls and one of 2n. What the longer one takes more is what n calls take, so the reads of the
counters and the first turns count for nothing. `empty` is the same sample of a function that does nothing, and for
calls that wait of one that gives its first argument back: the call, the loads of the arguments and the way from an
answer to the next arguments. It is printed and taken off, and the price of the model stands beside what is left. For
calls that do not wait that is the price of a turn of the same loop, whose calls overlap, less that of the loop around
nothing ([`Costs.overlapped`](../compiler/costs.puck)): a time between two calls, and not the time of one until it is
done, which `puckc prices` tells and which is longer. For calls that wait it is the time from one answer to the next.
The ratio of the two is only told on the processor that the model has, in cycles of its core. Where no sample is left,
or the middle one lies under the least that a call takes, so that twice the calls did not take twice as long, the
command says that the loop was not measured. A function that only stores can hide behind the call in the first loop.

Where the code begins, in a line and in a page, where the records lie and where the stack does moves what a call
takes, and each process and each other build has them elsewhere. So the rounds of a row are parted among eight places,
or as many as `--places` says, from 1 to 16. At each every function begins elsewhere, in a line of code too, if it
can, the records have pages of their own and begin at another line of a page, and the stack begins further down. The
seed says where. The time of a row is the mean over the places, of the middle sample at each. The least and the
greatest of these stand beside it (`places` in the table of one row, `lowest` and `highest` in JSON), without the
empty loop, and `spread`: how far another run may lie from this one in 95 of 100, by how far the places are apart
(Student's t), and a hundredth or 0.05 cycles more for what else differs between two processes. In a table of many
rows the column `places` has that as a part of the call, or of a cycle where a call takes less. `passes` beside it is
another thing: how far the two passes of this one run are apart, which says nothing of other places. A call that takes
so long that the time of a row is not enough for all places has fewer of them, and of one place there is no spread. A
row is far from the model (`*`, and `is_far` in JSON) only if both loops are more than a quarter off by more than that
spread. `fits_model` in JSON only says that the model is that of this processor.

The pages that the system gives move a call too, and no address shows it: a load can wait for a store to another page
at the same offset, by a part of the two addresses that they share. [samepages](../../tools/samepages/samepages.puck)
shows how much that is on a processor. A row whose places lie far apart is worth another run.

Whether an instruction takes the same time whatever its operands are is another question, which the checker has to
assume something of for code that handles secrets. [sametime](../../tools/sametime/sametime.puck) asks it of the
processor that it runs on, for the instructions that the compiler makes and for the cryptography of the library.

The thread stays on one processor. Where the system ranks the cores that is one of the highest rank: Windows tells the
kinds, and Linux the ranking of the processor's driver, firmware or scheduler. `processor` and `rank` in JSON say which
one it was and `highest_rank` what the machine has: a process that is held to slow cores stays on one of them. It counts the cycles of the core with `rdpru`, which a change of
frequency does not move. Elsewhere, or with `--tsc`, it counts the time-stamp counter, which is time. A sample is thrown
away if the system says that the thread did not run all the time or was moved, or if the core changed its frequency in
it, and the command says how many. No counter of a thread shows that the other thread of its core works, and the same
code then takes up to twice the cycles. So a loop of calls that do nothing runs before and after each sample. A sample
goes if that took a thirty-second more than at its calmest in the row, and a whole row if its calmest took an eighth
more than that of the rows before. The time-stamp counter shows no change of frequency, and a slower core looks there
like one that shares. So with that counter a sample may have beside it a loop that took up to an eighth more, if it took
the same before and after. Each round takes every loop twice in a drawn order. So the two passes tell how far a function
is from itself, and two functions meet the same cases in the same pass. Their difference is the middle one of these
pairs at each place and the mean of that over the places, between two numbers that say how far these are apart. With one
place they are those that the middle of 95 of 100 such draws lies in. Nobody can tell where that interval holds 0, where
the first function is as far from itself in the two passes, where fewer than eight pairs are left, or where the
difference is under 0.9 cycles or a hundredth.

On Linux it also says how many instructions a call ran, how many jumps, how many of these the processor guessed wrong,
and on Zen how many lines of memory it waited for and how many loads a store before them held up. These are read with
`rdpmc` in the same loops, from counters that `perf_event_open` gives to any user where `perf_event_paranoid` is at
most 2. What the empty loop does is taken off. That one has a return, but no loads of the arguments where no call
waits, so these count for the call there. Where calls wait it has the load of the first one, a move and a return. A
table of many rows says them under a row that is far from the model.

The longest cases are those that take the most steps in the interpreter. They are few and come again, so their
time is that of a processor that knows them.

`--ways flat`, `--ways bytes` and `--ways search` time [jumps that go one of many ways](../../spec/lang.md#many-ways-from-one-number)
as somebody asks for them: through a table with a distance for each number, as is usual, through one with bytes in front of
the distances where there are more than 256 numbers, or by comparisons alone. `--ways single` has one jump in a loop to which
all arms go back, where [each arm has its own](../compiler/threadedjumps.puck) else. `Shapes.dispatched` is a loop to clock them with, which goes one of 32 ways by a number of twelve bits
and reads and writes the memory of a guest.

`--inside <caller> <callee>` and `--apart <caller> <callee>` have the calls of one function in another go there,
whatever the inliner's limits say, with the names that `puckc prices --weave --each` prints. `--decisions <file>` times
both for each line of such a file, one right after the other, and prints a line of JSON for each.

`--judge <run>...` says of several such files, each of a run with another `--seed`, which side takes less. With
`--against <run>...` it takes as many files of `--json` from either side of a change, such as those of two compilers.
Take four runs a side: these find nearly all sides that are five times as far apart as a run is from the next. Three
miss about a third of them where few of the questions differ, and find them where most do. For each question, a row in one of its two loops, [`Samples.chance`](../std/maths/samples.puck) says how often
chance alone would have the means so far apart. A single question passes that at 5 in 100 for the same code on both
sides, as do two rows of three numbers that do not overlap and whose means lie further apart than either is wide: of a
hundred rows about five say something that is not so. So the questions are judged together, and of all answers no
more than `--share` percent (5) are chance in the mean. What differs by less than 0.9 cycles or a hundredth is told as too
little. Runs that share what goes wrong, such as a machine that something else uses in all runs of one side, look like a
difference: take the runs of both sides in turns.

A function over many elements can be faster for long rows and slower for short ones. So give it a block for each range
of lengths, with a length that is drawn, such as `workload to_8(n: u32 in 1..=8, seed: u64)` and
`workload to_32(n: u32 in 9..=32, seed: u64)`. Each is a row, and `--judge` says from which on a side takes less, and
what it takes more below that. With one length for all calls the processor guesses every jump, which hides what code with
more of them costs.

`--fit <run>...` takes files of `--json` from Linux on a processor that the model is of, and says what the clock has
beside the model for each wrong guess, each line that a call waited for, each load that a store held up and each call,
with how far that may be off. [Fits](../std/maths/fits.puck) works it out so that a few rows that are wrong by themselves
do not pull it along, and lists these. It takes 50 rows at least, and better some hundred that differ in what they do:

    for s in 1 2 3 4; do puckc measure src/std --json --seed $s > run$s.json; done
    puckc measure --fit run1.json run2.json run3.json run4.json

`--seed n` draws other cases, other places and another order, and the same `n` draws the same. `--budget s` gives each
row up to `s` seconds, of which it takes fewer once the intervals are narrow. `--baseline` times the code for every
processor on one that has code of its own. `--json` prints a line of JSON for each row: `bytes` are those of the function
alone, and `reached_bytes` those with all that it calls.

## Timing the compiler

`puckc times --commands` [times whole commands](commandtimes.puck) as whoever calls them waits for them, each in a
process of its own from its start to its end:

| Group | What runs |
|---|---|
| `link` | A first link of the compiler, and a link again |
| `check` | A first `check src/std`, and a check again |
| `cases` | `check --each cases` with 1, 2, 4 and more processes, each with nothing kept and then again |

A first one has an empty folder for what is kept, so it finds nothing but the lines beside the
[seed](../../bootstrap/seed/README.md). Those are the times that a landing message calls the cold link and the first
check. They are of a compiler that `puckc seed` has put there: any other whose prover differs settles the lines of the
library again, which takes a second or two of a first check. Name the groups that you want: the cases take most of the time by far. Each time is of so many runs (`--runs`, 3)
that take turns. Read the least one, and how far the others lie from it, since other work only makes a run longer.

`--against <puckc>` has another compiler in turn with this one, such as that of `git show <commit>:bootstrap/seed/puckc.exe`,
on the same sources, and says by [`--judge`](judging.puck) which takes less. `--json` prints a line for each run, and
`puckc measure --judge <file> --against <file>` takes such files too. Two compilers can differ by 2 % in a check only
because the loop of the [interpreter](../compiler/interpreter.puck) begins at another place of its line in the cache.

`puckc times` without `--commands` times the stages of builds within one process, beside
[times.txt](../../spec/times.txt).

## Where the time goes

`puckc profile` [looks](profiling.puck) about every millisecond where each thread of a run is, and tells how often it met
each function and each line of the source:

    puckc profile worlds/nightshift
    puckc profile worlds/nightshift --headless --seconds 30
    puckc profile worlds/nightshift --frames 2000
    puckc profile worlds/stroll --fresh --replay worlds/stroll/around.replay
    puckc profile mine/program --code -- its words

A world plays as `puckc run` plays it, with all of its options. If these do not say how, its ticks come as fast as they
compute, for 10 seconds or as many as `--seconds` says. Then it is saved and ends. It takes no edits meanwhile.
With `--replay` the world is played and not idle. Such a run is over with the replay, 600 ticks of a small world in a few
milliseconds, so it begins again and again until the time is over, each round a run of its own from the first tick. That
needs `--fresh`. A program
is linked into `out/profile`, gets the words behind `--`, and runs to its end if nobody says a number of seconds.

The table of threads says of how many looks each was at work in code, and in the system, where it works or waits.
`ticks` is the thread of the ticks and `helper` one that takes steps of its loops ([Team](../host/team.puck)). The others
have the names of the functions of the [scheduler](../node/scheduler.puck) that they run, such as `frame_thread`. The
functions are listed for each of these by itself, and the lines for all together. A function that was put into another one has
no samples of its own: the lines say where the code was written. What is not of Puck has the name of its file in brackets.

`--code` adds the machine code of each function with a tenth of all samples or more, with the share at each instruction, and
`--function <Module.function>` that of one. A sample is at the instruction that runs next, so one that waits has the time of
those that it waits for: look at what stands before it. The numbers of a few samples are chance. Of 100 there can as well
have been 80 or 120.

The [sampler](../host/win/sampler.puck) is in `puckc` and looks from outside, so the host, the node and the images are the
files of any other run, to the byte, and a run without it costs nothing more. On Windows it holds a thread that worked since
the last look for some microseconds. On a computer with other work a look waits until that thread gets a processor, and
the first lines say how many looks there were. On [Linux](../host/linux/sampler.puck) the kernel looks
(`perf_event_open`) and notes only threads that work. It allows that where `kernel.perf_event_paranoid` is at most 2.
Then `puckc` makes the code once more that was met, which comes out the same, to know its lines.

## Playing worlds

Worlds in a run share a store and [switch together](../../spec/lang.md#ports).
The host and the node come from the checkout above the current folder, or else above the program. The first
line of a run names that folder and the digest of the host, so start each side of a comparison in its own.
Use separate output directories for unrelated runs with the same world names.
Resume from the checkpoint’s plan. On edits migrate from what the node
[actually runs](running.puck). A refused field never enters the lineage
and needs no retirement. Keep the previous plans and layouts through failed
builds, restarts and momentarily empty files.

`--data name=file` gives the [data](../../spec/lang.md#data) of that name to every world that asks for it, and
`--text name=words` gives words. Both stay with the run directory, whose store has them as objects, listed in its file
`data`. A name without anything behind its `=` takes them back.

`--keep name=file` writes at the end what a world [exports](../../spec/lang.md#ports) as `name` into a file, without the
zeros behind it.

`--network` lets the world in the window, or with `--headless` the one that would be in it, send and get
[datagrams](../../spec/input.md#9-datagrams-between-machines) over UDP. Without it a world can ask for that and gets
nothing. `puckc page --serve --network` does the same for pages. `--find mate.local` looks this machine up before the
start and puts its IPv4 address in the place of that word in what `--text` gives, also with a port behind it as in
`mate.local:5030`. So a world, and a replay of it, knows only addresses.

`--replay <file>` has the players of a [replay](../../spec/input.md#10-replays) play the worlds from their first tick on
(`--fresh`). It names each state that is not as the replay says, and exits with 1. With `--headless` it runs as fast as it
computes. `--record` keeps what each world was given as a replay in bytes in the folder `saves` of the store, as an
installed game does with its host. It needs the first tick too. `puckc replay` checks a replay, and makes one that
people read of the bytes:

    puckc run worlds/stroll --fresh --record
    puckc replay out/run/stroll/saves/<digest> --out worlds/stroll/around.replay
    puckc run worlds/stroll --fresh --replay worlds/stroll/around.replay

`--beside` makes the first four worlds that run by themselves [parts](../../spec/input.md#who-has-the-focus) of the
window, in the order of their names. Ctrl+Alt+Enter, or a tap on the button of a gamepad with the sign of its maker, trades
their places.

## Lines for worlds that run

What comes on standard input of `puckc run` goes to the [console](../../spec/console.md) of its worlds: each line is a
script of one or more [lines](../../spec/console.md#1-lines), and gets one answer on standard output, in their order.

    printf 'at(600, tide.cast(size = 20)) Tide.fish\nquit\n' | puckc run worlds/harbor --headless --console

The first line opens the console. From then on all else goes to standard error. `--console` opens it at once, so
other programs find these worlds, and all but answers goes to standard error from the start. `--json` gives each answer as a
line of JSON. `--paused` holds the worlds before their first tick until `resume` or `step`, for scripts that name ticks
from 1 on. `--no-gamepads` keeps a window away from pads, and `quit` ends as Ctrl+C does. The end of the input ends nothing.
With `--record` a recording has what the lines asked for, and a replay needs none of them.

## Coding agents

`puckc mcp` gives the commands of `puckc` and the same console to a coding agent, by the
[Model Context Protocol](https://modelcontextprotocol.io) on standard input and output. Its tools never change. These are
for code:

| Tool | Arguments | |
|---|---|---|
| `rename` | `folder`, `name`, `to`, `root`, `paths`, `wait_ms` | [Renames](#renaming) in all files or none. |
| `ask` | `folder`, `name`, `root`, `paths`, `wait_ms` | Tells what a name is, what uses it and what it costs. |
| `check` | `folder`, `root`, `paths`, `fix`, `wait_ms` | Gives each mistake as data: `code`, `path`, `line`, `problem`, `fix`. |
| `puckc` | `folder`, `words`, `wait_ms` | Does any other command, one word in each element of `words`. |

Each call says the `folder` that it works in, so one server is enough for all worktrees. A [command](mcpcommands.puck)
writes and removes nothing outside of that folder but what is cached, except that `worktree` makes its folder beside the
checkout. `--in <dir>` and `--within <dir>` do both on a command line. With `root`, the paths are the folders in which
modules are looked up. `wait` with `cancel` ends a command that writes no sources. Longer answers than 40,000 bytes name
the file with the rest.

`rename`, `change`, `move` and `ask` are done by a [process](mcpworkers.puck) that stays as long as the session, one for
each of up to four folders. It keeps the programs that it has read, so only what changed is looked at again.

And these are for worlds:

| Tool | Arguments | |
|---|---|---|
| `exec` | `lines`, `run`, `wait_ms` | Says a script. What a world exports is no tool of its own: it is a line. |
| `wait` | `operation`, `cancel`, `wait_ms` | Gets what a pending operation came to, or ends it. |
| `capture` | `tick`, `run`, `wait_ms` | Gives the picture of a tick, and what the small compute passes of the world [came to](../../spec/console.md#4-reading-and-pictures) on the card. |
| `worlds` | | Lists the runs that can be reached, their worlds and operations. |
| `start` | `path`, `window`, `paused`, `seed`, `wait_ms` | Starts worlds for this session alone. |
| `stop` | `run` | Ends a run that this session started. |
| `describe` | `world`, `run` | Tells what there is to read and to ask for. |

The [declarations](mcp.puck) of these are also what reads a call. A call that would outlast its client answers `pending` with
an operation. How long a client waits is known for three of them. For another, or after a change of its setting,
say it with `--tool-timeout <seconds>`.

Runs that a session starts are headless unless it asks for a window, have no pads, and lie in `out/mcp/<session>`,
which goes when the session does. It also reaches what somebody plays with `puckc run --console` in the checkout, but
never stops it by `stop`.

The program is the seed, so an agent has what the checkout has. A server that began before the seed was replaced refuses
to start worlds and says so: it has to be started anew. Each client looks for a file of its own, at the root:

| Client | File |
|---|---|
| Claude Code | [`.mcp.json`](../../.mcp.json). The project [settings](../../.claude/settings.json) approve the server once the folder is trusted. |
| Codex | [`.codex/config.toml`](../../.codex/config.toml), once the project is trusted |
| Antigravity | [`.agents/mcp_config.json`](../../.agents/mcp_config.json) in a trusted workspace. Check the workspace server in `/mcp`. |

All of them read the one [skill](../../.claude/skills/puck-vnext/SKILL.md) of the repository. Claude Code looks for it in
`.claude/skills`, the others in `.agents/skills`, which is a link to that folder. When `core.symlinks` is false,
Git checks out a text file instead. Follow the link in [AGENTS.md](../../AGENTS.md) to read the skill directly.

[ConsoleTrials](../../tests/consoletrials/consoletrials.puck) is a client that tries both channels as a whole. Link
that folder alone, and run it at the root.

## A page of the web

    puckc page --serve

writes `out/page` and gives it to browsers of this machine at `http://127.0.0.1:8080/` (`--port` takes another port)
until Ctrl+C. The page has the worlds of the checkout, the host and this compiler as WebAssembly, and the sources
that an author needs. [Web](../../spec/web.md) says what the files are and what a browser has to have. `--made` writes
nothing and serves what is there. Folders of worlds that are not under `worlds` can be named, such as
`puckc page mine --serve`. Any server of files can show the folder, but without the two headers of the
[server](pageserving.puck) a browser runs a world on one thread.

The arrows or WASD are the stick, and the space bar, Enter, E, Q and both Shift keys are buttons. Gamepads, touch and
the mouse work too. A world goes on from its save on the next visit. `?play=pinball` shows that world alone.

A change of the text beside the picture goes into the world that plays, as with `puckc run`, and its state stays. The page
starts `puckc run` with the first change and gives it the word `--joins`, which only a page takes: the world plays already,
and the edit begins from the plan that the [log](running.puck) says it plays, whether it has a save or not. The
line below takes the commands of `puckc` over the sources in the page, such as `check --fix worlds/pinball`,
`ask Lists`, `run worlds/slice --ticks 600` or `why worlds/slice shape.pos --tick 5 --seed 7`. `show <path>` prints a
file that one of them wrote.

`puckc link` puts the modules of [`src/system`](../system/README.md) that a program imports to it by itself, those of the
system behind `--platform`. A path on the command line that has a module of that name goes before them.

Below the line of a world `compose` names the [fields that take the most of its memory](takers.puck). The state is there
twice, and what a pass reads six times more, once for each pass that reads it.

`puckc compose --platform web` writes the images and shaders of a page, and `puckc link --platform web` makes a
program for one. No browser is needed to try them: `check --web` runs each test as WebAssembly too, `states` plays
every world as that, and so do `run --end web` and, for browsers with wide arithmetic, `run --end wide`. What passed
as machine code and what passed as WebAssembly is [cached](../compiler/cache/cached_trials.puck) apart, so a change of
one back end tries only that.

`check --passes` also has the interpreter run what the [passes](../../spec/pir.md#312-one-of-many-ways) make of each block,
with the calls that they put into others, for both targets. It is for changes of the passes: a claim that a jump rests on
and that does not hold is told as such, where the machine code may only go somewhere else, or do the right thing by chance.
It says how many blocks did not run so, such as one that looks below its own frame once it knows that a processor is
there. A claim that no jump rests on can be false on a way that is not taken, where nobody
reads what it is about. The run of that input ends there, and nothing behind the claim is compared, which it says too: of
all sources, worlds and cases that is so for seven blocks: four of
[loops-over-each-kind.puck](../../cases/loops-over-each-kind.puck) that ask for the top bits of numbers, and three of
[the price model](../compiler/costs.puck).
Without anything kept it takes many times as long as `check`.

Plain `check` tries the blocks with the code that the limits of the inliner give: that the sources do what they say, on
every processor. A linked program and an image also have the copies that the [price
model](../compiler/invited.puck) puts in the place of calls. `check --invited` tries the blocks with these, and what
passed so is cached apart. It is for changes of the compiler, and before a merge.

`check --scribble` finds code that counts on memory [below the stack](../../spec/abi.md#below-the-stack-pointer). It does
all that `check` does, and for the first inputs of each block it runs the instructions one at a time and overwrites that
memory behind each. It is for changes of the compiler, and takes a few µs for each instruction. What passed so is cached
apart too.

A `property` whose parameters have secrets is run in that way by every `check`, [twice for each of its first four
inputs](../../spec/lang.md#documentation): the second time with other secrets, and the two runs have to be the same.
That takes as long for each instruction, and nothing for a block without secrets.

`check --why` checks the sources once more as [`why`](#asking-why) plays them, where each value has a note of its name.
A note changes no number, so what is refused only then is a fault of `puckc`. It is for changes of the checker, and
before a merge.

## Random hands

`puckc hand <world>` writes what a random player does as a replay. Each `--seed` is one, and `--mood` says how wild it
is: `calm`, `eager` or `frantic` ([Hands](../std/trials/hands.puck)). With `--watch <Module.field>` it plays the world
with `--seeds` of them, from their reports through the drivers and the seat, and [reads](fieldtimes.puck) that field
after each tick. Where it moves, the world plays once more with the same seed and without anybody. The command names each
hand with which the field is something else after the same tick, and says the first such tick, what both hold there, and
when a fault took itself back. So a clock is no find, and a fault of one tick is. A field of more than about 200 KiB is refused:
name a part of it. `--world a+b` names the worlds of a folder that has several, which `--watch` finds by itself, and it
looks at the field in each world that has it. The replays of these stay in `out/hand`, and the command leaves with 1.

The devices go to the first world of a folder by its name, as in a window. The last lines say in how many ticks which
world got something new from them, and where none did, the command says that nobody played and leaves with 2. A run that
does not end, or whose log names no recording, is named too, and the command leaves with 1:

    puckc hand worlds/stroll --watch Stroll.fault --mood eager --seeds 40
    puckc run worlds/stroll --fresh --replay out/hand/stroll/eager-23.replay

## What a save does again

`run` and `serve` keep the [session](../compiler/sessions.puck) of the last save. The next one takes
from it each module that would come out the same: its text is, and so is every interface that the
checker looked into and all code that its constants ran. The value of a constant that an interface shows
counts only where the text [names it](../compiler/shown_constants.puck). A module that is checked again and shows
what it showed before stops the change there.

Another process takes the modules from [files](sessioncache.puck) in `<out>/cache`, or in the
[folder that several trees share](#several-agents-on-one-machine): `compose`, `build`, `run`,
`serve`, `why` and `times` do, and `link` and `reference` in the folder of what they write. `check`,
`prices`, `ask --code` and the commands that look for names have theirs in `out/cache` of the checkout,
wherever they run. The file of a module is
[the memory that it lies in](../compiler/cache/cached_modules.puck), with a digest of the compiler, the text and
all that the checker read of others. Only the compiler that wrote it can read it. A module with tests
that `check` was asked for is checked once more with them, unless its [texts are known](#what-a-check-does-again).
`check --each` caches only what the cases import or name, and `seed` takes nothing.

That a line with `=>` holds is cached by itself, in the file `lines` for all modules and commands. Its
[key](../compiler/cache/cached_proofs.puck) covers all that this follows from: the code of both sides, of `when`
and of all that they call, what is known of the parameters, and the prover. A comment, another name or
another file asks nothing again, and an edit asks only about the lines that reach it. That a line does
not hold is never cached, so each check finds it out and says so. A proof is checked when it is found.
It stays with the module for `--cache-verify`, which checks it again. What the two sides cost has a key of
its own, which covers the code generator too, so a change there prices all lines again and proves none. Whether that is
too much is not cached: each check judges the price that it finds.

### What a check does again

That the blocks of a module passed is cached the same way, with the counts that the last line of `check` needs. It is
cached twice. `check` looks into the file `wholes` first, by [the texts](../compiler/cache/cached_wholes.puck) of the module
and of all that it leads to: what these import or name, what the language calls by itself, whose code they call, and who
implements an interface. The key also has the names of all modules that the command sees, the whole puckc and the processor. A module that
is found there is not checked with its blocks, not put together with what it calls, and not tried. Only one that passed
without a remark is there, so nothing that a full run says is lost. The names of the functions that the memory check
does not follow come with the module itself, which every command has in any case. So `link`, `prices` and the lines with
`=>` find the same modules as before, and `check --reference`, whose pages need what the checker made of the blocks,
takes nothing from `wholes`.

An edit of any text below a module, a comment too, or one module more in the program asks the second file, `trials`.
For its key the module is checked with its blocks and put together with all that it calls, and it is tried only if that
is something else. A module whose [key](../compiler/cache/cached_trials.puck) is there is not tried again: the last line is the
one of a run that tries all. The key covers the text of the module, all code that its blocks reach, their inputs, the
code of puckc that tries them, and the processor. A block that fails is never cached. A module whose blocks reach a step
that asks for the time, or for something of the processor that the key does not have, has no key and is tried each time,
and so are cases. What a block finds in a cell needs no key: each begins with cells that are zeros, and only it writes
there. Code that asks the processor [is told](../compiler/answered.puck) in a trial what the key says of that.

With `PUCK_PROCESSOR=least` a check tries blocks as on a processor of ISA 1 without SHA instructions. There a block that
asks first whether they are there runs as machine code, and one that runs them all the same is left to the interpreter. Their results are
cached apart from those of the processor as it is, by the same key.

The prover and what tries blocks are [parts of puckc](../compiler/own_code.puck): the linker puts a digest of the code
that each reaches into the program. So a new puckc proves and tries again only what the change can matter for. `link`
lists with `--cache-report` which modules each digest is of.

Which compiler a puckc is, for all else that it caches, the linker puts there too: the digest of the whole program as it
is without that. No command reads its own file for it, since `puckc seed` can put another puckc in that place while one
starts, and what the old one caches would then count as made by the new one. So a copy, a link to it and one that was
moved aside are the same compiler. A file that somebody changes after the link still takes itself for what was linked,
so change the sources and link again instead.
A puckc that was linked by one without this knows no name for itself. It caches nothing, takes nothing that others cached,
and `check --each` does not start. What it links knows itself.

A checkout has the `lines` of the library and of puckc beside the [seed](../../bootstrap/seed/README.md), so a folder
with nothing in it does not have to prove them. No command writes there but `seed`.

`lines`, `trials` and `wholes` hold [32768 results](../compiler/cache/result_caches.puck) each. With more, those go
that no command has used for the longest time, and none that the command which writes has used or made;
`--cache-report` says so. Two commands that end together write one after the other and lose nothing of each other. A
file that is damaged counts as empty.

`proofs` caches the rules of the operators that came out whole by themselves too, in `out/cache/rules`: each by its text
and the compiler. No other command asks for these.

Behind the lines with `=>`, `proofs` counts the calls of the functions that have such a line, in the code that
[Swaps](../compiler/swaps.puck) sees: each version of a function is there, and no function stands in another yet. That
is the code of each module with all versions that it has, whether a program calls them or not, and without its blocks. A
column says what became of a call: a line was `used`, it is `gone` with a call that read it, or why it stayed. Of
several lines the one counts that came furthest:

- `shape`: the call is not the left side of a line, as with a `b` that is no constant for `gcd(a = a, b = 0) => a`.
- `version`: no line is for this version, since `when` leaves it out or its type is `float32`. `alone`: nothing in the
  code calls the rest of the left side.
- `read`: something else reads what the left side worked out, so no fewer calls would be left. `circle`: the right side
  leads back to the function with the call. `deep`: the right side cannot be made there.
- `unknown`: the call has the shape, and a condition is not known there.
- `dear`: all holds, and the right side costs more with what is known there. `unpriced`: the model has no price.
- `shader`: the call stands in code for shaders, which no line changes.

The pass itself notes this while it decides, if [asked](../puckc/arrows.puck), so the count is what the compiler does.
With `--calls` each call has a line with its place and with what the pass knows there, such as
"needs `(b & (b - 1)) == 0`, known: `b` in 1..=4096".

`proofs --passes [<path>...]` asks something else: of each function in these sources, or in the library, whether what
[the passes](../../spec/pir.md) leave gives the same as the code that the checker made, [for every
input](../compiler/pass_proofs.puck) there is. It is for changes of a pass. Trials run a block for some inputs, and
this one goes through both versions with bits that nobody knows. What a step claimed before the passes is known then.
What a step claims behind them has to follow, as machine code trusts it. A mistake is told with an input that shows it,
once the interpreter has run both with that, and makes the exit code 1:

```
puckc proofs --passes src/std/maths/bits.puck src/std/maths/morton.puck
```

Of most functions that work with numbers alone it knows the answer in milliseconds. It says nothing of code that
reads or writes memory, nor of what the machine code makes of the steps, so it takes the place of no trial. A function
that is open is counted by the reason, and nothing is wrong with it for that. `--say` lists each function. `--upper` asks
for the code of the upper target, which other passes make. Nothing is cached: each run asks again.

With `PUCK_PROOFS=<folder>`, `check` settles all lines again and writes there what was asked about each and the
proof: [clauses as DIMACS](../compiler/questions.puck) in `.cnf`, and an LRAT proof beside them in `.lrat`, so
that a checker that others wrote can judge both. The head of a file says how to read it, and the file names all
that it takes as known. The `.txt` of a line says which file asks whether its sides can differ, or that no file
shows that the line holds. The files of a line are written when it is settled, and what that took goes back before
the next one, so the command takes no more memory than the longest proof of one line. Every program has the modules
that the language calls by itself and what these import, such as `Bits` and `Integers`, so the files of their lines
come with each program.

What is made of the code goes by
[two keys](../../spec/plan.md#1-products-and-their-keys), and an image that has to be made takes each
function that is the same from its last build: what others ask of it after [each pass](../compiler/cache/cached_steps.puck)
that puts others into it, and its machine code. Its steps are not cached, as those of a program take more
than a hundred megabytes. They are made again only where a function that changed takes them in. Images and shaders are made only for modules that have an instance
or whose functions the code of one calls: `puckc build` makes those of all modules. `run` and `serve`
follow every file that the last build read, also those of the standard library.

`link` caches the program that it wrote. Its key is the text of every file that it read, with their paths
and the options, so a second link of the same sources reads them, finds the program and checks nothing.
A link whose sources the checker remarked on is made again, so that the remarks are told again. After an
edit it takes the modules and each function that is the same from the last link, as an image does.

`link --reveals` lists each place of the program where a [secret](../../spec/secrets.md) becomes public, by the
function and the byte of its code that calls for it: `reveal` of a source is a call that stays one, so the list is
whole. `puckc ask <function> --code` shows that byte under its line.

With `link --upper` all code of the program is that of ISA 2, which `link` else leaves out: it makes one image for every
processor. Such a program [begins](../compiler/programs.puck) with code of ISA 1 that asks for all that ISA 2 needs. Where
the processor or its system lacks something, it says what on stderr and ends with 1. So a program made by hand can run
the code that `check` tries for that target.

`reference` goes the same way. The [pages](referring.puck) of the same sources are the files that the last run
[wrote](pagebuilds.puck), as long as these have what it put there. Else each page has a key of all that it shows: its
source, its interface, each place that it names as others see that, and what was made of the
[code of its functions](coded.puck). That goes by what a function reaches, as an image does, by its text, and by what the
worlds recorded of it. So an edit makes its page and those that show it, and a page of a module that is gone goes too.
`link --reference <dir>` and `check --reference <dir>` write the pages of their program. They check it in one session
for both, which also keeps what the names in it stand for, so its modules have other files in the cache than those of a
`link` without pages. The code of the compiler and of its commands is on no page: a function there reaches most of the
rest, and `ask --code` shows it.

Whatever a check or a pass begins to read has to become part of what is compared, or a save takes code that is wrong
and no test of the source finds it. `--cache-report`, or `PUCK_CACHE=report` for every command, says what was checked
and made, how many lines with `=>` were settled and priced and how, each version of a function for itself, how many
modules were known by their texts, checked with their blocks, known by their code, tried or without a key, and why,
and how long the parts of making images took, and with `run` how long each part of an edit took. With `link`,
`compose` and `build` it says how long each phase took. With `check` it says how long the check of the modules and the
trial of their blocks took, and how many modules and blocks each thread had. It names the five modules whose check
took longest, without the time for their lines with `=>`, which hangs on how many of these are known. With `check
--each` it says how many files of each kind there are and how many seconds their processes took for them, how many
processes it started and how many files one ended, and how many marks and bytes of records there were. Images of
several modules are made at the same time, each on a thread of its own, so their parts together can take longer than
the edit. Each has only its own functions from the last build, and none that another image makes just then. The
machine code of the functions that an image or a program has to make is [made on several
threads](../compiler/code_ahead.puck) too. What comes out never hangs on how many there are, and neither does what is
cached: `puckc hashes` links the compiler once on several cores and once on one, and `--cache-verify` with `--cores 1`
finds out again what more of them cached. `--cache-verify`, or `PUCK_CACHE=verify`, checks every module, proves and
prices every line, tries every block and makes every program, image, function and shader again that was cached, and
stops at the first that differs: then a key leaves something out. A result that differs goes from its file.
`PUCK_GUARD=1` and `PUCK_PROOFS` try every block too. `--cache-fault`, or `PUCK_CACHE=fault`, shows that the
comparison works: it does what `--cache-verify` does and changes one word of the first result that it takes, of a
trial by its code and of one by its texts with `check` and of a line with `link`, so it has to stop, and says so too
if there was none to change. Neither can find anything in a folder with nothing in it. `puckc edits` makes edits of
[20 kinds](varied.puck) in a program, saves each, and compares it with a full build. Taking an edit back is the first
save of a new process. Its counts say what a save did, and how much of that came out as something else. `--seed`
repeats a run. A module that was cached has no types and no shown interfaces any more: take what a later step needs of
these while it is checked.

`puckc states` plays each world four times: as machine code, as both [forms](../../spec/web.md#4-modules) of
WebAssembly that became machine code again ([WasmReader](../compiler/wasm_reader.puck)), and as code for every x86-64
while the node goes back every few ticks and plays them once more, as it does [after a
fault](../../spec/plan.md#a-tick-that-fails). In the first three ways it plays
each [replay beside a world](../../spec/input.md#a-test-of-a-world), and looks at what [a replay that somebody
watches](../../spec/input.md#what-a-watched-replay-may-leave) leaves in a store, and that none plays [without its
data](../../spec/input.md#data-of-a-replay). It then asks whether a world is
[one thing everywhere](../../spec/plan.md#2-one-world-everywhere) ([OneWorld](oneworld.puck), alone with `--one`): one plan
for Windows, Linux and a page, the same [rules](../../spec/plan.md#the-rules) by the compiler of the seed, after an edit
that is undone and after new names that only the source has, other rules after an edit of what the world does, one chain
and state after each tick whatever the code is made for, saves that go on with other code, and the same budgets refused
everywhere. It also saves into worlds that `puckc run` plays, since no build and no world alone shows whether a run
outlives its edits. It starts itself with copies of `slice` and `harbor` under `out/saves`: two edits, a mistake that has
to be refused, and its mend. Then it ends the run as Ctrl+C does and has the worlds go on from their save.
A run that dies or hangs is told with its exit code and what it said last. With
`PUCK_GUARD=1` a read of what an earlier edit gave back ends it at once.

Whether all worlds can be composed together is asked first: a module name that two worlds have ends it in seconds. What
was wrong stands once more at the end, with whether `--keep` wrote [the states](../../spec/states.txt). `puckc states
pinball` plays that world and its replays alone, and with `--keep` changes no line of another. It leaves out what is asked
of all worlds together, so it is no substitute for the whole before a push.

## Asking why

Trace the sources that ran. A write counts even if it repeats a value.
For loops, follow the last iteration that wrote the place. A save limits
how far back the trace can go. Across migration keep the old sources and
the switch tick. Without `--replay` seats are empty and peers send nothing. One that people read is played first, up to
the tick that is asked about, with what `--data` or `--text` gives it as for [a run](../../spec/input.md#data-of-a-replay).
A replay in bytes names its data, which has to be in the store that has the file, or in that of the run. It gives the question and delivery ticks but omits the remote
decision tick.

| Target | Interpretation |
|---|---|
| `Meadow.flock[3].at` | Current occupant of slot 3 |
| `Meadow.flock[3:1].at` | Generation 1 of slot 3, even after reuse |
| `Grove.flock[id].at` | Saved ID in that instance |
| `Lifts.cars[1].ride.ticks_left` | The current wait’s deadline or condition |
| Compute pass | Follow sampled fields at a tick. Kernel results last one frame. |

`--against` stops at the first difference even if values later agree.
Without a field it names every field that differs, one in a line with its first place and how many more places do. It says
that two ways part there, and never which of them is right.

| Against | Compared |
|---|---|
| `why <path> --tick n --seed 7 --against 8`, or `--against <other sources>` | Two histories, up to the first tick at which any field differs |
| `why <path> --replay <recording> --against <run>` | What the recording makes of the world, and the save in that run |
| `why <path> --out <run> --against <other run>` | The last saves of two runs, which have to be of one tick. If both were made with `--record`, also the first tick at which they differ |

A save is all that a run keeps of its states, so between two saves the first tick is not known. `states` plays a recording
with each code and has a digest of every tick, so there it goes to the first tick that differs and names the fields.

Prefix a directory named in hex with `./` to distinguish it from a seed.

## Renaming

`rename`, `move` and `change` take paths with `--and` between programs, or `--root <file>` and the folders in which
its modules are looked up. Of two modules of one name the one in the earlier folder counts.

They [keep](keptprograms.puck) what each name stood for when its module was right last. A mistake elsewhere stops no
rename: it writes the places of which it is [sure](namings.puck), and lists those that it left because nobody can say
now what they stand for. If nothing else in reach has the new name, only names can change, and nothing is checked
again. Else those modules are checked in which the new name can mean something else, and the PIR of their functions has
to be the same up to names, as for each move. That excludes stop messages, links, test blocks and machine code. `move`
and `change` need the modules that name the declaration to be right, and `change` writes also what is not right
afterwards.

What is known of the names goes [along](carriednames.puck) with a rename, so the next one in the same process checks
nothing again. `--cache-verify` compares that with a check.

A file that somebody else wrote since it was read stops all three. They write all files or none. Review references
outside `.puck` files separately.

## Native code

- Startup and thunks run before the [CPU check](../../spec/abi.md#1-the-puck-abi).
  Windows XMM saves at offsets of 1 MiB or more need `UWOP_SAVE_XMM128_FAR`.
  Reserve xmm0 for SHA steps. Use VEX with ymm and clear upper halves at calls.
- Inline only imports whose [bodies travel](../../spec/plan.md#1-products-and-their-keys).
  Plans can rebind other imports. Preserve entry frames, unwind data and
  the frame that owns each stack buffer.
- Include rounding bias when sizing [fixed formulas](../../spec/arithmetic.md#fixed-formulas).
  Even discarded low bits can break a midpoint tie.
- Locate a loop fault after `ret` by decoding `0F B9 05` and its RIP-relative
  displacement. Use module, function and loop ordinal. Line numbers would
  make comments change products.

## Reviewing native passes

- **Control flow.** Identify branches by position because PIR records
  compare structurally. Hoist work across a guard only if its proofs
  still hold. Before selecting a shared continuation for the second
  branch, clear the first branch’s deferred values and addresses.
  A path goes past the tests it [answers](../compiler/shortcuts.puck), but never
  past a loop’s head: a loop entered further in would have two.
- **Comparisons.** Reverse the branch on the original result. Opposite
  ordered relations are both false for NaN.
- **Constants.** Restrict [constant folding](../compiler/worked.puck) to
  simulation calls. Node code can query the processor.
- **Several cores.** [Split](../compiler/shares.puck) runs before inlining, so the
  function of a range is inlined, priced and cached like any other. A pass that
  follows it may not assume that a `stack` buffer is untouched by a call that
  does not get its address: the context hands addresses on.
- **Addresses.** Fold narrower arithmetic into a 64-bit address only
  when it cannot wrap. Views may overlap. Preserve [load order](../compiler/joins.puck)
  and the width of each read, but for the vector lanes that
  [packed.puck](../compiler/packed.puck) reads or writes as one access
  ([PIR §3.4](../../spec/pir.md#34-words-that-threads-share)). Read no byte
  the program does not. Only `lookup` proves a read stays in an
  immutable table.
- **Allocation.** A result can reuse a dying operand’s register, and so can
  a register that a [form](../compiler/forms.puck) takes for itself. Check
  every operand and address still to be read before overwriting it.
  Include implicit writes to `rdx`. Check displacements after adding the
  frame offset and for each word of a multiword operand.
- **Flags.** A parallel move that zeros a register with `xor` can destroy
  a pending comparison or carry. Preserve both across moves.
