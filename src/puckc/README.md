# puckc

Use `puckc help` for everyday commands, `puckc help compiler` for compiler tools
and `puckc help <command>` for the arguments, defaults and limits of one command.
Use `-h` or `--help` alone or immediately before or after a command for the same page.
The [command table](commandline.puck) supplies the options for help and argument checking.
Each command has a module here. The compiler itself is in
src/compiler. See [language rules](../../spec/lang.md),
[programs checked as cases](../../cases/README.md), [product keys](../../spec/plan.md#1-products-and-their-keys)
and the [seed](../../bootstrap/seed/README.md), with which a checkout begins.

This program is the [compiler](../compiler/README.md) itself.

## Choosing a command

| To produce | Command | Default location |
|---|---|---|
| Compiled modules, interfaces and shaders | `build` | `out/o` |
| World plans and migration descriptions | `compose` | `out/o` and `out/w` |
| A running world with a save | `run` | `out/run` |
| A standalone program | `link --platform windows`, `linux` or `web` | Entry name with the system suffix |
| A browser page | `page` | `out/page` |

Use `--out <dir>` for a directory and `--out-file <file>` for one file.
`page --serve` builds before serving. `page --serve-existing` serves the files already on disk.
`check --links` checks links in documents and source comments without accessing the network.
Where `check` and `format` walk a folder, they leave out what the repository's `.gitignore` files and `info/exclude`
ignore there. A folder or file that is ignored itself and is named counts whole.

A platform selects the system. An ISA selects the instructions. Native `--isa baseline` means ISA 1
and `--isa upper` means ISA 2. On the web, upper enables wide arithmetic. For example, compare
`run <path> --platform web` with `run <path> --platform web --isa upper`.
`check <path> --platform web` adds WebAssembly trials to the native ones.
`check --program <name>` takes the files of a program of the checkout, so that nobody has to know which files go
together. Each [source list](../../programs) `programs/<name>.sources` gives one check group. Every Puck file under
`src`, `tools` and `tests` is in one of them, which [a landing](#landing) holds. A new file belongs there, a new module name that
another file of the program has in another program. The check of a program runs the tests of its files on the machine of
the check, also of those for another system: they cannot call a system.

Put the command first. Each option value occupies a separate word. Quote a value with spaces.
Use `--and` between complete programs. For a link, `--target Linux` selects the [Linux target](../../targets/Linux.puck).
A target declared in the input can use the same backend with different bindings.

### One module of a name

Two declarations of a module in different files with different text conflict. The order of the paths and their
directory names cannot decide which is meant. Give providers distinct names and declare the interface that each
implements.

### Binding an interface

A target declares default bindings. A [program](../../spec/lang.md#9-interfaces) declares its entry and any
overrides, for example `program Trial { entry Main bind Disk = MemoryDisk }`. A world or node names each
separately built image at the instance. A caller imports the contract.

Give refactorings their names first and `profile` its paths first. Only `profile` forwards words after `--`.
Exit 0 means success, 1 means failed work or a difference, and 2 means invalid arguments.
A rejected invocation does no work. `format`, `check --fix`, `check --update-cases` and `states --keep` write all changed files or none; `check --fix` leaves unfixable errors to report after applying automatic fixes, and changes no file where one that it wrote would not parse. `format` names each file that it cannot read or that has a mistake, formats the others and exits 1. Review those changes before keeping them.

If the checker stops with neither code nor a message, the command ends with
`CHK01` and the place. That is a fault of puckc, not of the program. Leave gaps in
the checker in Reasons.

The memory check does a fixed amount of work on a function and then stops, and a use of released memory behind that
goes unreported. `check` then does not say that all checks passed: it says how many functions were not judged whole and
why, also where it reports mistakes. It also counts the functions that call one of these, and those above them, across
modules but not through a table. `--unjudged` names all of them, and `--memory-work <number>` gives the memory check
another amount of work for one command. The exit code does not change.

`check --each` gives its files to processes of puckc itself, one for each core
or as many as `--cores` says. A fault that ends puckc on one file so ends one of these:
that file fails with the code of the process and the line of the fault, the others are
checked, and the command ends with 1. [Cases](../../cases/README.md#how-they-run) shows
what that looks like.
[Trials](../../tests/checktrials/checktrials.puck) start a `puckc`, end one of these processes and read what the run
says, and they edit a program whose blocks passed to see that what is kept notices it. They also have
[`profile`](#where-the-time-goes) name the hot line of a program that is known. Link and run them after a change of one of
these.

`puckc check --links` follows the links of the documents and of the comments in sources, and ends with 1 if one leads to no file
or to no heading. Run it after a heading or a file gets another name. Give it files or directories, or omit paths for the checkout including the skills.
It skips `out` and other hidden directories in a checkout scan. Source options such as `--fix` and `--json` cannot accompany `--links`.

`puckc check --unreached` follows each checkout program and world separately. Give it paths to
check one program instead. It uses the same resolved names as `ask`. Calls, function addresses,
types, constants and member references count. Imports alone, local names, strings and comments
do not. An entry and its callable exports, the instances and exports of a world, all exported
functions of each node instance (including threads called by ordinal), and the arithmetic
functions requested by the compiler start the search.
Instance arguments can name a module even without an instance of it.
Seats and data feed the inputs. State fields and world exports can be read by the host,
the console, MCP, replays and `why`. Console arguments are compiled beside the world's
sources. Since future commands are unknown, the check counts every export of those
sources as reached, including exports of helper modules. The standard library added
to a program gets no such exemption. A call through a contract reaches the matching exports of its
implementations in that program. The tick and shader
bodies of an overload share a name. Unlisted source folders have their own scope. What one takes from
other folders stands in its file `beside.sources`, a path from the root of the checkout on each line. In interface
templates the check includes generated `hear_` calls and the capacities read from `view`,
resolves qualified names of imports and binds
`{Name}` to the interface modules. It considers every conditional branch of a template.

A module or function can be `unreached and untested`, reached by test blocks (`tests only`),
or reached by a program under `tests` (`trials only`) without being reached by the product.
A function, type or constant exported but named only locally is marked `only within module`.
Types exposed through public signatures and fields count as uses by their callers (T029).
The checkout report lists standard library findings separately. Trial programs count as programs.
The command ends with 1 for other non-library findings or if the search cannot finish.
Trials add and remove instances in copies of `tests/edits` while the worlds run. The check
counts the modules there as possible instances. It does not execute the edits.

The compiler itself runs at ISA 1. Before starting a command it checks that baseline
and names the first missing feature on stderr.

`states` says in one line if the processor has nothing of ISA 2, since then no world ran as code for it. A test that can
reach a SHA instruction runs in the interpreter alone without SHA-NI.

`check --arm64` also runs the tests as ARM64 code in `puckc` itself ([ARM64 §6](../../spec/arm64.md#6-how-the-code-is-tried)),
and its last line says so. Without a program, write it behind the paths or before another option.

`check --arm64 <program>` also makes an ARM64 program for Linux of the tests and has it run by that program, such as an
emulator, or by one that starts it in a container. Arguments for it can stand behind its path in the same word. The
checkout has to have the same place there, since the file is named from the folder of the command.

When a module fails, it shows nothing to those that import or name it. They are still checked: what is wrong by itself
is told, and what only follows from the missing module is passed over.
An ordinary check stops at the first fault of an item. Only a failed item is checked
again to write messages while its names and proofs are available. Keep the words and
edits together by subject, as in TellRanges.

[Files](../compiler/files.puck) owns one arena per source. Preorder makes each subtree
a contiguous interval. Index side tables by the same node numbers.
Keep the assembler, decoder and listing on the same [instruction table](../compiler/instructions.puck).

## Mutation testing

`puckc mutate src/std/memory/heaps.puck` tests the `Heaps` module. Add `--only class_of` to mutate just that
function. `--only` takes the name of a function or constant. The path selects the module.

A module that imports others needs them beside it. For a file of the checkout, `--program` names a program that has them:

```sh
puckc mutate src/compiler/prover/relations.puck --program puckc --only comes_again
```

Only the named files are mutated, and only their tests run. The files of the program are read for what those import.
A mistake in what is read is shown, and nothing is mutated.

Each mutation changes one expression in memory. For example, it might replace `<` with `<=`.
The compiler checks each mutant separately and runs the tests in the interpreter. A large module
can take hundreds of checks. The source files stay unchanged.

When the tests miss a mutation, the compiler looks for an input that distinguishes the mutant from the
original. For a constant it tries functions that use it. If it finds a difference, it shows the change
and an input to add to your tests, and exits with status 1. By default it shows up to three locations per
declaration. `--all` shows the remaining locations and mutations for which it found no distinguishing input.
The summary counts individual mutations, including multiple changes at the same location.

A mutation is **not judged** when no test fails but something that could have told of it did not run: the
interpreter gave up a test that reaches the change (any test, for a constant), it gave up the comparison with the
original, or no comparison could be written, as for a parameter that no `property` can draw. It counts neither as
detected nor as missed. `mutate` shows where and why, and exits with status 1.

## Memory that is given back

`--memory` tells after each phase how much memory the arenas of the command have committed, the most that this was at
one moment of the phase, and what holds it. At the end it tells the most that each purpose had, each at a moment of its
own, and the most that all had together at one moment, with the phase of that. The system may count another number: it
counts pages that were touched, and those of files too. What a [cache](#what-a-check-does-again) spares is no phase. A
worker process tells its own.

`memory that stays` counts the modules whose memory did not go back once they were read, since a word of what the
compiler knows of them may still lead there. The program gets the same answer. Behind a change of the compiler such a
line mostly says that a list still shows memory that was to go. A number that looks like an address can bring it too.
The look goes over the words of what is known of the module and follows no view, so it is a net and not a proof. No
standing case plants a view that it misses. A trace has a piece `stay` for each.

The checker refuses a view that is used after its memory was [given back](../../spec/lang.md#functions-that-give-memory-back),
where it can trace it. A read that it cannot trace, such as one through an address, is often silent, since another
arena gets the same addresses. After a change that gives memory back earlier, run the commands that it
serves with `--guard`. Then [arenas](../std/memory/arenas.puck) never hand out the addresses of a closed arena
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

With `--guard` the addresses that closed arenas have used count too, since nobody gets them again.
Arenas begin with 1 MiB at most there.

A command over many programs reads one after the other and lets each go before the next. Keep what a later step reads
as text or numbers of its own, not as a view into a program.

## Several agents on one machine

Give each agent a worktree of its own. Run `puckc worktree shapes` in any checkout. It prints the path of
`.worktrees/shapes` under the main checkout. A new branch starts at the calling worktree's HEAD. An existing
branch keeps its commits and must be free. Use its exact spelling even on Windows.

A name has up to 100 ASCII characters. Separate parts with `/`. Start each part with a letter, digit or underscore.
Dots and hyphens may follow. Avoid consecutive dots, a final dot, a `.lock` suffix and Windows device names.
`HEAD` and `remove` are reserved. Keep the checkout path short enough for Git's private directory under
`.git/worktrees` as well as the worktree itself.

From another checkout, `puckc worktree shapes --remove` removes the worktree and keeps its branch. Git refuses
tracked changes and untracked files, but **ignored files go with the worktree**.

Claude Code calls `puckc worktree --hook` through its [settings](../../.claude/settings.json). It sends the name
to create or the absolute path to remove on standard input. In the Codex app choose Settings > Worktrees >
Worktree root to put managed worktrees in the same folder. Antigravity keeps its own managed worktrees inside its
app data directory with no setting to change that root, so create a worktree with `puckc worktree` and open it in
Local mode.

Give all of them one build cache, outside the worktrees: `--cache-at <dir>` with each command. A build then takes what another tree made of the same sources, and after an
edit checks and makes only what differs. Commands have to run from the root of their worktree, since the paths of the
sources as they are named from there are part of what is compared. Any number of commands can use the folder at once.
`seed` takes nothing from there.

What a command is told it is told by its arguments, not by the environment. A variable whose name begins with `PUCK_`
and that nothing reads is refused before any command begins, with its name. Those that are read are `PUCK_LIVE_*` of
the live trials, whose values are credentials and are never shown, `PUCK_HOME`, `PUCK_PANE`, `PUCK_PARENT` and `PUCK_CLOCK` of the
[app](../app/README.md), which builds worlds with `puckc` and has them play in its pages, and
`PUCK_ALLOW_MAIN_PUSH` and `PUCK_ALLOW_FORCE_PUSH` of the [push hook](../../.githooks/pre-push).

A command works on one thread for each core of the machine, or on as many as `--cores` says, up to all threads of the
processor: with twice as many as there are cores each core has two. It checks
modules at the same time, each once all that it needs is checked, and settles their lines
with `=>` side by side. `check` also tries their blocks that way. Each thread more
takes memory for the modules that are under way: linking the compiler takes about 410 MB on one core, 540 MB on four
and 710 MB on eight, and a check of the library with an empty cache 110, 230 and 380 MB. A check of the compiler with
all its blocks takes 0.7, 1.1 and 1.5 GB, and with `--platform web` 1.1, 1.9 and 2.6 GB. So give each of several agents its
share of the cores with `--cores 4` with each command. `check --each` keeps all its cores at work all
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

`puckc ask Module.function --alike [<path>...]` suggests up to five other functions to review, ranking
behavioral matches before word-and-type matches and `src/std` first within each tier. It takes the same
paths and `--and` as a name lookup. Without paths it searches the checkout's programs (including
`tools`) and worlds. Use narrower paths if more than one declaration has that name.

The name cache keeps words, written types and normalized body tokens by source file. For instruction,
loop and sample comparisons, the search selects functions with the same written result and parameter
types in any order, ignoring trailing `in` ranges. Parameter types that start with a capital letter
count alike so records can match across renames. This filter can miss the same computation with a
different number of parameters or a different spelling of a type.

The search uses the first program that includes each file. It reads selected modules and their
dependencies as for a name lookup, then lowers the selected functions and their callees without
applying source rewrite rules. A change in a dependency can repeat that work unless every selected
function in the file uses only built-in scalars, its parameters and literals. Where the compiler
can trace all calls and tables, it reuses samples by the content of the lowered code and everything
it calls. Use `--trace <file>` to see [where its time went](#what-the-threads-of-a-command-did).

Each suggestion includes the signature, the first sentence of the doc comment when present, and the
evidence. Behavioral evidence compares normalized body tokens, loop updates, instruction fingerprints, and
sampled results on supported scalar inputs or a single byte view. The search tries argument permutations
for up to four lowered arguments and uses the declared order above that limit. For
small straight-line functions the compiler also tries to prove equality or find a counterexample for the
paired lowered inputs. Word-and-type evidence requires either the same written signature (ignoring `in`
range constraints) with the same name or at least two shared words, or the same name with the same non-void
return type and either a multi-word name or a shared parameter type and two shared summary words. At most one
closing line tells whether this function was compared by behavior or only by words. Check source contracts
and intent before sharing a function.

`puckc ask <Module.function> --code` shows the instructions of a function, and `--steps` the steps that they are
chosen from, behind the passes and in the [text form of PIR](../../spec/pir.md#3-instructions-and-the-text-form). Use
`--steps` to see whether a pass did what it is for: a load that left a loop, a branch that is gone. Lanes are not in
them: those come behind, in front of the choosing of instructions, and show in `--code`.

`puckc ask Module --code` lists the exports with code of their own. Use `std` for the library. The total counts
code shared between exports once and includes the functions they reach. Add `--called` to see the internal calling
convention, where a caller can pass a large struct by address. Offsets and branch destinations are hexadecimal. A jump through a table names it, and the table
shows the destination of each index after the last instruction. The header counts instructions before any tables
and gives the first six bytes of the SHA-256 digest of the linked code and tables. For a function that takes a
block, the listing names the callers by line and shows the versions made for the blocks it was given.

A listing says what is there, not what runs: a loop in lanes can stand in the code with a question in front of it that
never lets a call in. `puckc ask <Module.function> --code --ran <path>` runs the examples, properties and identities of
those files that come to the function, one instruction at a time, and shows in front of each instruction how often it
ran. It needs x86-64 and a system that can stop behind each instruction, and else says `not run here`. An instruction
takes some µs and of each block the first 262144 are counted, so it takes a second or two for each block that comes
there, and it says where one had more. It counts one thread, so it takes no world.

### Loops in lanes

`puckc loops <path>...` says how many loops of the code of these files run in
[lanes](../compiler/native/lanewise.puck), and why the others take one turn after the other, with the step that has no
lanes. It counts the loops of the made code, so one that was put into two callers counts twice, and leaves out the
tests. `--isa upper` judges them for Zen 4. `--places` also
[lists each loop](../compiler/whole/loopcounting.puck): where it is, and whether it runs in lanes or why not.

    puckc loops src/std
    puckc loops worlds/nightshift
    puckc loops --places src/std/text/timetexts.puck

Of an enum it also lists each `match` whose `else` takes some of the variants, and how
many. Of a variant it lists those whose `else` takes that one, which no name there shows.

Of a function that code of a processor can call, `ask` says what a call costs on a Steam Deck, for which it builds the
module. See [how to read estimates](../../spec/budget.md#reading-an-estimate).

## Measuring

`puckc measure` times the call of a [`workload`](../../spec/lang.md#what-a-function-usually-gets) on the processor
that it runs on, as code that went through the passes. Name
`Module.function` for its blocks, a module or a path for all of theirs. `--compare-function Module.other` times the same
calls of a second function of that module.

[spec/shapes.puck](../../spec/shapes.puck) has shapes of code that show what goes on between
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

With one `workload` to time, on a Zen 2 or a Zen 4, the code that is timed is made with what its cases did, and the
price model's cycles of that code stand below the row, each with the clock over it. So the model is checked wherever a
machine measures. With several rows no case has a say in the code and no model price is printed.

Probing puts each function into two loops. In one no call waits for another, and nothing
reads what a call gives: it is in its registers. In the other each call waits for the answer of the one before. The
cases are those of the block, drawn once and taken in a new order in every pass, since a processor learns jumps
that come again. Their records are written and read once before each loop, and are no more than the first cache holds
where 64 of them fit into it. A function over long arrays finds these in the second cache. `--fit-l1` gives each loop as few calls as it takes for their records to stay in the first one, and
adds up as many loops for a sample; a call that reads more than half of it alone still leaves it. The command says how
much a loop goes through. The setup of the block is no part of a call. The buffers of a case lie behind its numbers, and
a call finds them as the block left them.

A sample is a loop of n calls and one of 2n. What the longer one takes more is what n calls take, so the reads of the
counters and the first turns count for nothing. `empty` is the same sample of a function that does nothing, and for
calls that wait of one that gives its first argument back: the call, the loads of the arguments and the way from an
answer to the next arguments. It is printed and taken off. For calls that do not wait what is left is the time between
two calls, which overlap, and not the time of one until it is done, which is longer. For calls that wait it is the time
from one answer to the next. Where no sample is left,
or the middle one lies under the least that a call takes, so that twice the calls did not take twice as long, the
command says that the loop was not measured. A function that only stores can hide behind the call in the first loop.

Where the code begins, in a line and in a page, where the records lie and where the stack does moves what a call
takes, and each process and each other build has them elsewhere. So the rounds of a row are parted among eight places,
or as many as `--layouts` says, from 1 to 16. At each every function begins elsewhere, in a line of code too, if it
can, the records have pages of their own and begin at another line of a page, and the stack begins further down. The
seed says where. The time of a row is the mean over the places, of the middle sample at each. The least and the
greatest of these stand beside it (`layouts` in the table of one row, `lowest` and `highest` in JSON), without the
empty loop, and `spread`: how far another run may lie from this one in 95 of 100, by how far the places are apart
(Student's t), and a hundredth or 0.05 cycles more for what else differs between two processes. In a table of many
rows the column `layouts` has that as a part of the call, or of a cycle where a call takes less. `passes` beside it is
another thing: how far the two passes of this one run are apart, which says nothing of other places. A call that takes
so long that the time of a row is not enough for all places has fewer of them, and of one place there is no spread.

The pages that the system gives move a call too, and no address shows it: a load can wait for a store to another page
at the same offset, by a part of the two addresses that they share. How much that is depends on the processor: an
i7-1255U took 171 to 193 ns in place of 106 to count 300 keys in 16 of 256 pages, and 478 in place of 65 to copy 8,000
bytes into one page that began 64 bytes further on than its source. A row whose places lie far apart is worth another run.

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
goes if that took a thirty-second more than at its calmest in the row, which is the time that a tenth of them stay under, and a whole row if that took an eighth
more than in the rows before. The time-stamp counter shows no change of frequency, and a slower core looks there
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
waits, so these count for the call there. Where calls wait it has the load of the first one, a move and a return.

The longest cases are those that take the most steps in the interpreter. They are few and come again, so their
time is that of a processor that knows them.

`--judge <run>... --compare-runs <run>...` says which of two sides takes less, by as many files of `--json` from either
side of a change, such as those of two compilers, each of a run with another `--random-seed`.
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

`--table` prints a table with tabs and a row for each loop: its cycles, its bytes, and on Linux what the counters say.
`--fit <table>...` says of such tables, or any with named columns, what one of each cause costs, and how far that may be
off. `--of` names the column that is explained and `--by` up to six with the causes, of which `1` is the same for each
row. With `--name` rows with the same word there count as one, with their mean. [Fits](../std/maths/fits.puck) works it
out so that a few rows that are wrong by themselves do not pull it along, and lists these:

    for s in 1 2 3 4; do puckc measure src/std --table --random-seed $s > run$s.tsv; done
    puckc measure --fit run1.tsv run2.tsv run3.tsv run4.tsv --of cycles --by wrong,fills,held,1 --name name

`--random-seed <number>` draws other cases, other places and another order, and repeating a seed reproduces them. `--budget <seconds>` gives each
row up to that many seconds, of which it takes fewer once the intervals are narrow. `--isa baseline` times the code for every
processor on one that has code of its own. `--json` prints a line of JSON for each row: `bytes` are those of the function
alone, and `reached_bytes` those with all that it calls. The `isa` field identifies baseline, upper or both. Loop results include the number of `layouts`.

### The machines that measure

| | Steam Deck OLED | Steam Machine | Desktop PC | Surface Laptop 5 |
|---|---|---|---|---|
| Says of itself | Galileo, family 23, model 145 | Fremont, family 25, model 124 | Ryzen 7 7800X3D, family 25, model 97 | i7-1255U, family 6, model 154 |
| Stands for | most players | most players | the high end of players, and the authors | nobody |
| Measures | Zen 2, ISA 1 | Zen 4, both ISAs | Zen 4, both ISAs, and what an author waits on | nothing |
| Fast cores | 4 of Zen 2, up to 3.5 GHz | 2 of Zen 4, up to 4.8 GHz | 8 of Zen 4 | 2 performance cores, up to 4.7 GHz |
| Their threads | 0 to 7, in pairs 0-1, 2-3, 4-5, 6-7 | 0 and 6, 4 and 10 | 16 | 0 and 1, 2 and 3 |
| Slow cores | none | 4 of Zen 4c, 3.54 GHz as measured | none | 8 efficient cores, up to 3.5 GHz |
| Their threads | | 1 and 7, 2 and 8, 3 and 9, 5 and 11 | | 4 to 11 |
| Clock without boost | 2.8 GHz | 3.2 GHz | 4.2 GHz | |
| Power | 4 to 15 W for the whole chip | 30 W for the processor | | 15 W, up to 55 W |
| Last cache | 4 MB | 16 MB | 96 MB | 12 MB |

Linux gives one highest clock for all threads of the Steam Machine. There only `acpi_cppc/highest_perf` tells the kinds
apart: 196 for Zen 4 and 144 for Zen 4c. Clocks, power and kinds are those of [Valve](https://www.steamdeck.com/en/tech/deck),
of [a review of the Steam Machine](https://www.club386.com/steam-machine-review/) and of
[Intel](https://www.intel.com/content/www/us/en/products/sku/226259/intel-core-i71255u-processor-12m-cache-up-to-4-70-ghz/specifications.html).
Threads and caches are what each system says.

All of the first three are targets, and a timing from any of them counts. The desktop PC has a GeForce RTX 4070 and 32 GB, and is the one an author sits at: how
long a build, a check or the editor takes is measured there, with all its threads and with one. A timing of one core
names the thread. None is taken while something else works the machine.

## Where the time goes

`puckc profile` looks about every millisecond where each thread of a run is, and tells how often it met
each function and each line of the source:

    puckc profile worlds/nightshift
    puckc profile worlds/nightshift --headless --seconds 30
    puckc profile worlds/nightshift --frames 2000
    puckc profile worlds/stroll --fresh --replay worlds/stroll/around.replay
    puckc profile mine/program --code -- its words
    puckc profile --self -- check --cores 1 mine/program.puck

A world plays as `puckc run` plays it, with all of its options. If these do not say how, its ticks come as fast as they
compute, for 10 seconds or as many as `--seconds` says. Then it is saved and ends. It takes no edits meanwhile.
With `--replay` the world is played and not idle. Such a run is over with the replay, 600 ticks of a small world in a few
milliseconds, so it begins again and again until the time is over, each round a run of its own from the first tick. That
needs `--fresh`. A program
is linked into `out/profile`, gets the words behind `--`, and runs to its end if nobody says a number of seconds.
`--self` profiles `puckc`: it is linked of the sources in the checkout, the same [list](../compiler/whole/seeding.puck)
of which `seed` makes it, for this system, and the words behind `--` are its command.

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

### What the threads of a command did

`--trace <file>` on any command writes what each of its threads worked on and when:

    puckc check --trace out/check.json mine/program.puck

The file is JSON as viewers of traces read it, such as Perfetto. It has a line for each piece of work that a thread
took, which is a function wherever the compiler works on one at a time. The category of a line is its stage, of which
[Traces](../compiler/traces.puck) has the list. A line says how much the piece was in bytes, nodes or steps where its
stage counts something, `kept` where an earlier command had made it, and `after` with the piece that it waited for
last. The phases of the command and the waits of threads that had nothing to do stand beside the pieces.

A thread writes its lines when 64 KiB of them are full, when one is older than a tenth of a second and when it ends,
each time in one step behind the file. So the file can be read while it grows, and after a command that was killed,
where only the bracket at its end is missing. The processes that a command starts, as `check --each` does, write
behind the same file under their own numbers.

At its end the command sums up what it told itself: each phase with the threads that were at work in it, and each
stage with the pieces that were made and kept, their time and the longest one. Of calls that were
[worked out](../../spec/lang.md#what-makes-a-constant) since their arguments are known (`call`), and of those whose run
had no answer (`call given up`), it also says how many steps they took: one alone can take 4,194,304, and no limit holds
for all of them together. Each thread runs a call for itself, so the numbers differ with the threads. A phase in which pieces were told also
says how long the thread of the command was in no piece of its own and in no wait: that is work which nothing tells,
such as starting threads or what lies between two stages. What its processes told is in the file alone. `not told`
names the phase in which threads shared work for a thousandth of a second or more and told no piece of it: writing
files, laying out refactorings and mutation testing do not tell theirs. `the trace is not whole` counts the pieces that found no lane or
no memory and the texts that the file did not take.

Nothing that a command makes or says of a program hangs on a trace. Without `--trace` a piece costs a comparison where
it begins and one where it ends, and the look-up of the names that it would tell. What the functions of a module do
with memory is told for the module as one piece. `--cache-report` says what was taken and what was made, and no times.

## Playing worlds

Worlds in a run share a store and [switch together](../../spec/lang.md#ports).
The host and the node come from the checkout above the current folder, or else above the program. The first
line of a run names that folder and the digest of the host, so start each side of a comparison in its own.
Use separate output directories for unrelated runs with the same world names.
Resume from the checkpoint’s plan. On edits migrate from what the node
actually runs. A refused field never enters the lineage
and needs no retirement. Keep the previous plans and layouts through failed
builds, restarts and momentarily empty files.

`--data name=file` gives the [data](../../spec/lang.md#data) of that name to every world that asks for it, and
`--text name=words` gives words. Both stay with the run directory, whose store has them as objects, listed in its file
`data`. A name without anything behind its `=` takes them back.

`--export <name=file>` writes at the end what a world [exports](../../spec/lang.md#ports) as `name` into a file, without the
zeros behind it. To keep an exact number of bytes, have the same world also export a `u32` named
`name_export_bytes`. For example, `kept_export_bytes` gives the size of `kept`, including any trailing zeros.
The command fails if the count occupies anything other than four bytes or exceeds the export's capacity.

`--card software` has the node draw with [SoftwareCard](../gpu/software/card.puck), the card that draws on the
processors, in the place of `VulkanCard()`. No window opens: the node gets [Offscreen](../os/offscreen.puck) in the
place of that of the system, and the picture stays in memory, 1280 by 720. With `--frames n` it draws n frames with no
wait between them and tells what each pass took, in the table that it prints for any card. When the run ends, the last
frame is stored as a file of the kind PPM, and a line of the log that begins with `picture:` names it. A frame program
that the launcher cannot map is refused (`FRM10`) and not drawn. The option is refused beside `--headless`, `--ticks`,
`--devices` and `--platform web`, and where the node of the run is made already or has no `VulkanCard()`: no other card
takes its place.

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
    puckc replay out/run/stroll/saves/<digest> --out-file worlds/stroll/around.replay
    puckc run worlds/stroll --fresh --replay worlds/stroll/around.replay

`--split-screen` makes the first four worlds that run by themselves [parts](../../spec/input.md#who-has-the-focus) of the
window, in the order of their names. Ctrl+Alt+Enter, or a tap on the button of a gamepad with the sign of its maker, trades
their places.

## The folders that a command empties

A command of puckc takes files away only in a folder that it made. It marks such a folder with a file
`puck-made` before it writes there, and holds it with a lock in `puck-lock` while it takes files away. A folder that holds
files and no marker is left as it is, and the command says so. No command empties the root of a
disk, a home folder, a checkout, or the folder that it works in or one above it.

An `out/` folder of a build from before the markers is refused like that: `out/cache`, `out/states`, `out/watched`, or a
store under `out/run`. No command marks such a folder by itself. If `puckc` made it and you put nothing of your own into
it, put an empty file `puck-made` into it and run the command again. Else move it away, or remove it yourself. A store
under `out/run` holds the saves of its worlds: removing it removes them.

## Lines for worlds that run

What comes on standard input of `puckc run` goes to the [console](../../spec/console.md) of its worlds: each line is a
script of one or more [lines](../../spec/console.md#1-lines), and gets one answer on standard output, in their order.

    printf 'at(600, tide.cast(size = 20)) Tide.fish\nquit\n' | puckc run worlds/harbor --headless --console

The first line opens the console. From then on all else goes to standard error. `--console` opens it at once, so
other programs find these worlds, and all but answers goes to standard error from the start. `--json` gives each answer as a
line of JSON. `--paused` holds the worlds before their first tick until `resume` or `step`, for scripts that name ticks
from 1 on. `--devices none` keeps a window away from pads ([which gamepads](../../spec/input.md#7-devices-and-players)),
and `quit` ends as Ctrl+C does. The end of the input ends nothing.
With `--record` a recording has what the lines asked for, and a replay needs none of them.

## Editing

`puckc language` answers an editor by the
[Language Server Protocol](https://microsoft.github.io/language-server-protocol/) on standard input and output, so any
editor that speaks it can use it. It writes no source.

[OpenTexts](opentexts.puck) checks an open text with its imports first. The first whole check goes on even if
somebody types. A new text can be checked on another thread meanwhile. Once the program is known, a look borrows
its modules to read names in the changed text. After 0.3 seconds of quiet it checks the rest of that text and then
the whole program, including worlds. A new edit ends a look or a later whole check.

Only syntax and name errors can appear early. `puck/judging` gives the editor the URI, version and reason while the
program still owes an answer. Only the whole check can clear the marks. Questions about known names use the last
reading and [move the places](textchanges.puck) to the current text. References that need files nobody has read yet
wait for the program. The proofs of
the checks are kept in the folder `cache` under `out/editor`, or under the directory of `--out`, for the next server.

The messages are those of `puckc check` for the same texts, except that what only a trial of the blocks finds is not
among them, and that a mistake of a world can show beside a failed block. `puck/try` tries the block at a `line`, or
all, in the interpreter, and with the option `triesOnSave` a save does: what failed is then shown, and `puck/tried` says
what each block gave. A block counts as passed only where its module is right and all of it was tried. `puck/blocks`
lists the blocks of a text. Rules and what only the making of code finds are not shown. A client can ask for the colors
of a range of lines alone (`textDocument/semanticTokens/range`), as the [editor of the web player](../editor/README.md)
does for the lines in sight, and report files that changed on the disk (`workspace/didChangeWatchedFiles`).

A rename answers with the edits. A variable or what a module keeps to itself is renamed in its own file at once, and a
port, an instance or an export of a world in all files that use it. For all else a [thread of its own](errands.puck)
asks what `puckc rename` would change, on a copy of the program under `out/editor`, or the directory of `--out`. A name
that reaches the whole checkout is asked of the checkout itself, and refused while an open file differs from the disk.

One thread reads the messages and another answers them ([Language](language.puck)). [Replies](replies.puck) writes the
answers: one that there is no memory for goes as an error with the request's id.

## Coding agents

`puckc mcp` gives the commands of `puckc` and the same console to a coding agent, by the
[Model Context Protocol](https://modelcontextprotocol.io) on standard input and output. Its tools never change. These are
for code:

| Tool | Arguments | |
|---|---|---|
| `rename` | `folder`, `name`, `to`, `root`, `paths`, `wait_ms` | [Renames](#renaming) in all files or none. |
| `edit` | `folder`, `edits`, `root`, `paths`, `wait_ms` | [Replaces, adds and removes](#editing-by-name) declarations by name, in all files or none, and checks them. |
| `ask` | `folder`, `name`, `root`, `paths`, `source`, `alike`, `code`, `called`, `isa`, `wait_ms` | Shows a declaration, its uses and cost. With `source`, shows the text and code for `edit`. With `alike`, suggests up to five similar functions. |
| `check` | `folder`, `root`, `paths`, `links`, `fix`, `trace`, `each`, `passes`, `scribble`, `platform`, `reference`, `wait_ms` | With `links`, reports broken links in `said`. For sources, `diagnostics` lists each problem and any suggested edits. |
| `puckc` | `folder`, `words`, `wait_ms` | Runs other commands, for example `["mutate", "src/std/input/textinput.puck"]` for [mutation testing](#mutation-testing). |

Each call says the `folder` that it works in, so one server is enough for all worktrees. A command
writes and removes nothing outside of that folder but what is cached, except that `worktree` makes its folder beside the
checkout. `--in <dir>` and `--within <dir>` do both on a command line. With `root`, the paths are the folders in which
modules are looked up. `wait` with `cancel` ends a command that writes no sources. Longer answers than 40,000 bytes name
the file with the rest.

Each command is a process of its own. What it reads of the programs it keeps in the
[cache](#what-a-save-does-again), so the next one looks again only at what changed.

And these are for worlds:

| Tool | Arguments | |
|---|---|---|
| `exec` | `lines`, `run`, `wait_ms` | Says a script. What a world exports is no tool of its own: it is a line. |
| `wait` | `operation`, `cancel`, `wait_ms` | Gets what a pending operation came to, or ends it. |
| `capture` | `tick`, `run`, `wait_ms` | Gives the picture of a tick, and what the small compute passes of the world [came to](../../spec/console.md#4-reading-and-pictures) on the card. |
| `worlds` | | Lists the runs that can be reached, their worlds and operations. |
| `start` | `paths`, `window`, `paused`, `seed`, `wait_ms` | Starts worlds for this session alone. |
| `stop` | `run` | Ends a run that this session started. |
| `describe` | `world`, `run` | Tells what there is to read and to ask for. |

Pass `paths` as an array of file or directory names. For example, `{"paths":["worlds/slice"],"paused":true}` starts a paused run. Use named arguments for options. A path cannot stand in for a switch.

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

## Landing

    puckc land 0.0.2

runs what a landing runs, in the same way on every system, and holds it against landing 0.0.1. A landing is named by
its version, and the seed commit, the tag `puckc-0.0.2`, the archives and the editor extension carry that one name.
`--before <M>` names another one to hold it against, which is needed where the last number is 0 or the name is no
version. The landing keeps its results in `out/t0.0.2`, and the builds of its worlds in `out/cache-0.0.2`. It needs `src` and `tools` as Git has them, and else says `NOT CLEAN`. It rebuilds the
[seed](../../bootstrap/seed/README.md), so run it whole on the machine that is meant for that. `--seed-by <compiler>`
makes the first seed with another compiler than the one in the checkout. Where `--only` leaves the seed out, that
compiler runs the groups, so a landing can be tried without touching the seed.

The group `own` checks the program `puckc`, `own-web` checks it once more with `--passes --platform web` and
`scribble` with `--scribble`, `programs` each other program of `check --program`, and `covered` holds the
Puck files that Git has under `src`, `tools` and `tests` to those programs. A file in no program makes the landing `BAD`
and is named, unless [the list](landings.puck) of those that no check takes on the machine of a landing has it with why.
The list is empty.

`web-check` is the group that runs the compiler inside a page: it makes a page, and under node
[`checks.mjs`](../../tests/pagevisits/checks.mjs) has the compiler of the page build and check each world, whose answers
are held against those of `check` here. A world that the page cannot build or answers otherwise is wrong. The page runs
the tests as WebAssembly, so it has to finish all that machine code finishes here.

The groups are [a table](landings.puck): the name of each, what it waits for and on how many cores it runs, what it
runs, what it keeps, what it holds against the landing before and what makes it `BAD`. The seed comes first and alone.
The seed that was made does the rest, each group in a process of its own: side by side, each once its cores are free,
the earlier of the table first. What they say comes in the order of the table. `programs` checks its programs side by
side in the cores that it has. `--only <group>`, as often as wanted, runs those alone in `out/t0.0.2-only`, which is
nobody's baseline.

`cases`, `std-web`, `passes`, `explain`, `own`, `own-web`, `programs` and `scribble`, which check the compiler and the
library, each run from an empty cache of their own, and the table says `cold` behind them. A check that finds verdicts
in its cache reads fewer files, and in that smaller program other functions go into each other, so it tries other
machine code than a check of the whole. The other groups share `out/cache-140`, which is emptied when the landing begins,
so nothing in a landing comes from an earlier one. `states` has a cache of its own, which it empties itself.

A landing also empties `out/cache`, the cache of every command in the checkout that names none, and says so. In a
checkout where you work, your next build and check begin from nothing. No group takes that folder. One that is there when
the landing ends was filled by a `puckc` that something started without handing on the cache, or by you meanwhile, and
the command ends with 1. So a line `// puckc ..` of a case names no `--cache-at`, which makes `cases` `BAD`, and code
that starts `puckc` hands on what [`Shell.held`](shell.puck) gives.

Beside `ok` and `BAD` a group has two words of its own. `known`: nothing is wrong that was not before, and something
fails or stays unjudged. Its line says how much of each kind and names it: every failure, and of the blocks and functions
that are not judged the first ten, with the file that has all. Where a `check` only counts what it did not judge, the
line says that count: `check --each` for `cases`, `passes` and `explain`, and each other check for the functions that
were not judged whole for memory, which only `own` asks for by name. `unheld`: something had nothing to be held against,
such as a list that the landing before did not keep, or nothing could be compared. Neither fails the landing.

A group that runs a `check` passes it where that ends with 0 and reports `All checks passed.`,
`No check failed, but not every block ran every way.` or
`No check failed, but not every function was judged for memory.`. It asks with `--one-way` for the list of the blocks that did not
run both in the interpreter and as machine code, which names each by its file, function, kind and why, and also for
those that ran both ways for some of their inputs only, and keeps both. A block that did not run both ways and that the
landing before did not have among those, or one more of a name, makes the group `BAD`; a landing before that kept no
list is `unheld`. A program that the landing before did not check has nothing to be held against: `programs` names it
as `unheld` and keeps its blocks, so that the next landing holds them. In the same way `worlds-1` names a world that
the landing before did not run, whose state has no text there. One that ran both ways for all its inputs before and
does for some now is noted by name and is no fault, since how many inputs the interpreter finishes moves with every
change of code. `explain` holds the cases that fail in the same way: one that fails anew or says something else is
`BAD`, and one that fails no longer is noted.

`own` also asks its check with `--unjudged` for the functions that the memory check did not judge whole, and keeps their
names in `own-unjudged.txt`. A function that the landing before did not have on that list makes the group `BAD` and is
named, until `--unjudged <Module.function>=<why>` says why it is there: the group notes the reason and keeps it in
`own-unjudged-why.txt`, and a reason that answers no new function is noted. One that left the list is noted. A landing
before that kept no list leaves the group `unheld`. Where the check does not pass, the list of the landing before is kept as it was.
The functions that call one of these, and those above them, are counted beside it, and no count of them makes a landing
`BAD`. `cases` keeps the programs with a function that was not judged in `cases-unjudged.txt` and notes the new ones,
since such a case tests nothing for memory there.

`lanes` counts, with [`puckc loops`](#loops-in-lanes), how many of the loops of `src/std` and of each world run in
lanes, and keeps the list of them. A loop of the source that both landings have is `BAD` if fewer of its copies run in
lanes and more stay. Loops that are gone or new are counted and are not `BAD`. A program whose loops the landing before
did not list is held by its two counts, so that fewer in lanes and more that stay are `BAD`, and leaves the group
`unheld`.

`worlds-1` holds the digests of the worlds against those of the landing before, and where they differ the texts of the
states. A world whose state differs by its text makes it `BAD` and is named, until `--changed <world>=<why>` says why it
does: the group tells the reason and keeps it in `worlds-changed.txt`. A world with `(no text)`, where a landing has no
text of its state or the two have not as many, stays `BAD`. A reason that answers no world is told.

`worlds-counted` has the processor count the instructions of each world's ticks on one core, in three runs of a minute.
A world that takes 1 percent more a tick than in the landing before is `BAD` and named with both numbers, until
`--moved <world>=<why>` says why it does: the reason is kept beside its count. One that takes less is told. Where the
state is another too the line says so and is judged the same. It needs no quiet machine, and it says nothing of time.
Linux gives the count to every user unless `kernel.perf_event_paranoid` is above 2. Windows gives it to no program
without an administrator, so there the group says `no counter here`, holds nothing and is `unheld`.

Each group says `name:`, its word, what there is to say and how long it took. A group that compared nothing is `BAD`,
or `unheld` where its rule lets it have nothing to compare, and one that ended without a verdict or did not run is `BAD`.
The table at the end has a line for each, and the command ends with 1 if one is `BAD`. The line also says what the group
took, beside what it took in the landing before: its seconds, the processor time of all its processes together, and the
most memory that a single one of them had. `-` is what nobody measured, and none of it decides a verdict. The seed has
`-` for the last two, since the first process of a landing makes it and only the groups behind it are measured: it would
have to be a process of its own too. `costs.txt` keeps the numbers, in nanoseconds and bytes.

The folder of a landing is what the next one is held against:

| File | What it holds |
|---|---|
| `commit` | The commit that the landing began at |
| `puckc.exe` or `puckc` | The seed that it made, which that commit does not have |
| What the table names under what a group keeps | What that group found |
| `costs.txt` | What each group took |
| `table.txt` | The table at the end, as it was said |
| `landed` | The names of these, written once all groups have run, whatever their verdicts |

All of that is looked for before anything is removed. A commit that is no ancestor of HEAD, or a file that `landed` names
and that is not there, is `NO BASELINE`, and nothing changes. A folder without `landed` needs `commit` and
`cases-new.txt`, and with a file `by-land` its seed and what its groups compare. A group that `landed` does not name keeps
its first result and is `unheld`.

Each group writes what the programs said to files of the landing, and the words of a verdict say where to look. Some
groups read files of the checkout that Git does not have:

| Path | Group | |
|---|---|---|
| `out/held/<folder>/*.puck` | `hold` | Small programs whose first line says `// wrong` or `// right`. Without a folder it is `BAD`. |
| `out/reproductions/*.puck` | `kept` | Programs that have to be answered as they were. Without one it is `BAD`. |
| `out/known-world-checks.txt` | `worlds-check` | The failures of the worlds that are known. Without the file none is. |
| `out/known-states.txt` | `states` | The lines in short of `states` that are known. Without the file none is. |

`pages` needs `node`, and is `BAD` without it. Where the layout of states changed with intent, `--keep-states <why>` has
`states` write what it expects anew: review and commit what it wrote.

## A page of the web

    puckc page --serve

writes `out/page` and gives it to browsers of this machine at `http://127.0.0.1:8080/` (`--port` takes another port)
until Ctrl+C. The page has the worlds of the checkout, the host and this compiler as WebAssembly, and the sources
that an author needs. [Web](../../spec/web.md) says what the files are and what a browser has to have. `--serve-existing` writes
nothing and serves what is there. Folders of worlds that are not under `worlds` can be named, such as
`puckc page mine --serve`. Any server of files can show the folder, but without the two headers of the
[server](pageserving.puck) a browser runs a world on one thread.

A page holds what a player needs. `puckc page --compiler-sources` puts the compiler's sources in it too, as the file
`tree`, and the line below the text of such a page takes `page`: the compiler of the page then builds the page under
`/out/page`, itself in it, with its sources again. Only that command fetches the file. It takes minutes and close to all
the memory that a page has. It builds no host and no node, and takes those of the page it runs in. A page made without
the option refuses the command.

The arrows or WASD are the stick, and the space bar, Enter, E, Q and both Shift keys are buttons. Gamepads, touch and
the mouse work too. A world goes on from its save on the next visit. `?play=pinball` shows that world alone: a link names a
world, not its folder, and `?play=tide` also plays the worlds that share the folder `harbor` with it.

A change of the text beside the picture goes into the world that plays, as with `puckc run`, and its state stays. The page
starts `puckc run` with the first change and gives it the word `--joins`, which only a page takes: the world plays already,
and the edit begins from the plan that the records say it plays, whether it has a save or not. The
line below takes the commands of `puckc` over the sources in the page, such as `check --fix worlds/pinball`,
`ask Lists`, `run worlds/slice --ticks 600` or `why worlds/slice shape.pos --tick 5 --seed 7`. `show <path>` prints a
file that one of them wrote.

`puckc link` puts the modules of [`src/system`](../system/README.md) that a program imports to it by itself, those of the
system behind `--platform`. A path on the command line that has a module of that name goes before them. It adds `Stops`
too, by which [every linked program for x86-64 says why it stops](../../spec/executables.md#4-a-program-that-stops-itself),
and refuses a program with another module of that name.

`puckc link --platform uefi [--arch x86-64|arm64]` makes an application for the firmware of a machine with no
system ([spec/uefi.md](../../spec/uefi.md)).

Below the line of a world `compose` names the [fields that take the most of its memory](takers.puck). The state is there
twice, and what a pass reads six times more, once for each pass that reads it.

All code that a command writes to be played or stored went through the optimization passes, which is the form that
`check` runs: that of `compose` and `build` as of `link` and `run`. So a line with `=>` of a module counts in all of
them.

`puckc compose --platform web` writes the images and shaders of a page, and `puckc link --platform web` makes a
program for one. No browser is needed to try them: `check --platform web` runs each test as WebAssembly too, `states` plays
every world as that, and so do `run --platform web` and, for browsers with wide arithmetic, `run --platform web --isa upper`. What passed
as machine code and what passed as WebAssembly is cached apart, so a change of
one back end tries only that.

Use `puckc proofs <path>...` to see how each identity line was decided and the estimated time and size
of both sides where they were weighed. For each function the lines call, the report counts the original
calls that disappeared and those that stayed in the named sources. `--calls` lists their locations.
It compares callee and source position before and after rewriting, before inlining. A call can disappear
with its reader. The counts cannot assign it to a particular line or explain why a call stayed.
Asking about sources without identity lines fails.

Give one operator rule in quotes, as in `puckc proofs "x + 0 => x when exact(x)"`, to ask about every
choice of types that it allows. A rule that allows none, stays open or has a counterexample fails.

Use `puckc proofs --passes <path>...` to compare each plain function that gets steps in the named sources,
including versions made for callers. A function that needs a type or a block from a caller has no steps by itself.
Use `--program puckc` to supply the compiler's imports when asking about `src/compiler src/puckc`.
Each function stays a root through the rewrites, optimization and final branch pass. The comparison ends at PIR,
before changing the calling convention or choosing machine instructions.

For a body that names no other code or data, equal steps, operands, values and contracts suffice.
Otherwise the two walks share input bits. A claim in the original code restricts the inputs where its path runs.
The second walk has to establish each of its claims and give the same results. Every byte of a local stack buffer
that the passes leave uncleared may have any value until a store reaches it. A difference prints a call to try
in the module. For instance, asking about `cases/a-chosen-buffer-keeps-its-zeros.puck` checks both choices even
without its property.

Each attempt has 4,096 steps including turns through loop bodies and switch entries, 32 nested calls and regions,
1,024 stack bytes on each side, 32,768 gates and 100,000 solver steps per question. It handles scalar integers and
truth values, direct calls, branches and local buffers with constant byte offsets. Overlapping slices
of a buffer share the same bytes, including stores through either view. Passing one to a function
checks its promised byte count, multiplied by the view length when the contract says so.
Loops within the step budget run turn by turn. For larger bounds or no declared bound, the walks
must agree on entry and on one arbitrary turn including the decision to continue. Each nested loop
has its own proof. Loop state includes the bytes of live stack allocations. A new stack allocation
or slice during an inductive turn leaves the proof open. The walks share an arbitrary exit state.
A difference on a state that may be unreachable leaves the proof open.

Both walks must reach a fault under the same conditions with the same message address.
The command visits callees before callers. Where walking through calls left a function open it can
use the proofs already in hand. An indirect call treats the supplied function as part of the input.
Calls must agree in order, target, convention, argument and result types, arguments and guard.
Both walks get the same arbitrary results. A local pointer passed to an opaque call leaves the proof open.

When expansion fills the gates, a second attempt uses induction for shorter loops too and can
match variable products of 32 bits or more by operands, type, overflow mode and guard.
Each operation matched this way gets a shared arbitrary result. A difference still needs a concrete input.
For a bounded loop the prover can use the bound on a carried counter once the original gates
show that it starts at zero and goes up by one on every turn.
For unsigned division by a power of two a shift and mask give the quotient and remainder.
For signed division or a width above 32 bits the walks can also match operations with the same
operands, signs and guards. The prover checks the divisor and overflow claims and shares an arbitrary
result across the two operations. If that leaves room for a difference the proof stays open.

For references and views the walks must touch the same addresses in the same order under the same conditions, store the same bits
and agree on the claimed readable sizes. Each load gets arbitrary bits shared between the two walks.
This covers aliases without assuming that references are disjoint. A sequence of such reads may be
impossible in real memory, so a mismatch there leaves the proof open. A local buffer number is distinct
from any caller address. A choice between the two leaves the proof open. The walks share symbolic
addresses and elements of immutable tables only after the types, lengths and bytes agree.

Each function gets one verdict. `PROVED` means all inputs agree. `DIFFERS` prints a witness and exits with 1. `NOT PROVED` names the reason, including a
work limit, and counts toward the totals without failing the command. Compare the named results between
heads to detect lost proofs. No functions or an incomplete report fails the command.

`--out <folder>` writes the question of each proved function
as DIMACS (`.cnf`) and its LRAT proof (`.lrat`). The file's comments describe the inputs and assumptions.
An outside checker can verify the clauses and proof. It still trusts the translation to gates.

`check --passes` also has the interpreter run what the [passes](../../spec/pir.md#312-one-of-many-ways) make of each block,
with the calls that they put into others, for both targets. It is for changes of the passes: a claim that a jump rests on
and that does not hold is told as such, where the machine code may only go somewhere else, or do the right thing by chance.
It says how many blocks did not run so, such as one that looks below its own frame once it knows that a processor is
there. A claim that no jump rests on can be false on a way that is not taken, where nobody
reads what it is about. The run of that input ends there, and nothing behind the claim is compared, which it says too: of
all sources, worlds and cases that is so for seven blocks: four of
[loops-over-each-kind.puck](../../cases/loops-over-each-kind.puck) that ask for the top bits of numbers, and three of
the price model.
Without anything kept it takes many times as long as `check`.

Plain `check` has the interpreter run the blocks as they are written, and the processor what a linked program has of them.
The code of each function goes the same way as for `link`: the passes, and behind them the one step of a `match` or of a
chain of questions, which the processor runs as a jump through a table. So where only the machine code fails, a fault of
`puckc` is likely, and the message says so. `--passes` adds the two other ways: the interpreter runs what the passes
leave, and the processor the blocks as they are written. With `--platform web` they run as WebAssembly as the passes leave
them too. It is for changes of the compiler, and before a merge.

`check` also makes what a world has of each module with a `tick`: that, its `begin` and its exports, also where no block
calls them. A program that passes does not stop the compiler when a world is made of it.

The blocks run as machine code of each ISA that the processor has, with the sources read and proved once: of ISA 1, and
of ISA 2, whose registers are twice as wide and whose loops take turns under a mask. The report says which these were,
and where the processor has nothing of ISA 2 it says that. `--isa baseline` runs ISA 1 alone and `--isa upper` ISA 2
alone. `--isa both` asks for the two and is refused, as `upper` is, where the processor lacks ISA 2.

The interpreter runs the steps in front of what only a back end reads, so a chain stays a chain there and large structs go by
value, with `--passes` too: only the machine code and the WebAssembly try a jump through a table. And no block runs what
only the image of a world has, whose long loops several cores share, or what a `workload` counted, by which `measure`
and `price` arrange their code.

A block tries a jump only with a number that the passes cannot know. A `match` whose number is a constant in an
`example` is worked out before any code is made. A `property` draws its numbers where it runs.

`check --scribble` finds code that counts on memory [below the stack](../../spec/abi.md#below-the-stack-pointer). It does
all that `check` does, and then runs the first instructions of each block one at a time and overwrites that memory behind
each. It is for changes of the compiler, and takes a few µs for each instruction. Where it makes that code it also has
each proof look whether going back from a guess left all that it knows as it was, and one that did not is a fault of
`puckc`.

What `--passes`, `--scribble` and `--platform web` find of a file as a whole is not kept, so such a check reads the files
again. Of its runs of blocks [those that are known](#what-a-check-does-again) do not run. What a plain check finds is kept
for the ISAs that it ran, so a check for others reads the files again too.

A `property` whose parameters have secrets is run in that way by every `check` that runs x86-64 code, [twice for each
of its first four inputs](../../spec/lang.md#documentation): the second time with other secrets, and the two runs have
to be the same. That takes as long for each instruction, and nothing for a block without secrets.

## Random hands

`puckc hand <path>` writes what a random player does as a replay. Each `--random-seed` is one, and `--mood` says how wild it
is: `calm`, `eager` or `frantic` ([Hands](../std/trials/hands.puck)). With `--watch <Module.field>` it plays the world
with `--seeds` of them, from their reports through the drivers and the seat, and reads that field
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

`run` and `page` keep the plan of each world and node with the files that it names, what the sources declare and the
host, each in a file of its own. A key is the digest of all that a result follows from: the compiler, what was asked,
each source with its path and, for a plan, the plan that the store has of that world, whose states the next one takes
over. The folder of the store is no part of it. So a run into another folder takes what an earlier one made, and a save
makes anew the plans of the worlds whose sources it changed and takes the rest.

What has to be made again is not made from nothing. `run`, `page`, `compose`, `build` and `link` keep what was proved
and checked of each function, what the [passes](../compiler/passes/keptwalks.puck) made of it, and its code, in one
[pack](../compiler/whole/packs.puck) for each thing that is built: an edit proves and translates the functions that it
reaches. `link` keeps the program too, and takes it where the sources
and what is asked are the same.

All of that lies in `<out>/cache`, for `link` in `cache` beside what it writes, or in the
[folder that several trees share](#several-agents-on-one-machine). Any number of commands can use it at once. Every file
takes the place of the one before in one step. Every file but `lines` says which compiler made it, which alone reads
it. A file that cannot be written, as where
Windows keeps the one before while another command reads it, is named with the reason, the command goes on, and what it
would have held is made again. `why` and `check`
take none of the proofs and code, and every command that is not named here but `check`, `ask`, `rename`, `change`,
`move` and `edit`, which keep something too, makes all that it needs anew.

### What a check does again

`check` caches for each file that nothing is wrong with it, with its blocks counted and what was remarked on it, in the
file `verdicts`. The next one looks at the texts first. A file whose [stamp](../compiler/whole/verdicts.puck) is there is not
read, not proved and not tried, and what is said of it is said again. With nothing changed no file is read at all.

A stamp covers the whole puckc, the processor, the text of the file itself, and the code of all that it leads to: what its code
and its tests name, what the language calls by itself, and who implements an interface. A comment or a test of
another file asks nothing again. Of what its comments link to it covers the heads. A file with a world hangs on every
other world of the command. What the check really looked into is held against that each time, and where it is more nothing is
cached and `check` says so.

A file that has to be read again because a body below it changed is seldom one whose functions have to be checked for
memory and secrets again: that hangs on what they can see of the others, which are the heads, the summaries, the bodies
that a constant ran, and the body of a function that a call hands one place to twice. So `verdicts` also has for each module that nothing was said of its functions, by a
[key](../compiler/whole/recalling.puck) of just that.

A module can put into a struct of another module what ends with a part of that struct. So a new line there can make a
file wrong that does not name it. Each file has what it learned of the types of others beside its verdict, and a
verdict holds only among the same ones.

A file with something wrong is never cached, and one whose blocks read the counter of the processor, or meet an
[instruction that it lacks](../../spec/lang.md#documentation), is checked each time, as are cases. `--cache-report` names the files that have to be checked. `--cache-verify` checks all of them, and ends with 1 where the
cache says something else.

With `--processor least`, `check` takes the processor for one of ISA 1 without SHA instructions, and with AES, where
it chooses which blocks run as machine code. A block that meets an SHA instruction in the interpreter is left there and
counted, and one that the interpreter gives up is counted as not tried to its end. One that asks the processor first
runs as machine code, where the processor answers as it is. What such a check finds is cached apart from what one
without the option finds.

What came of each run of a block is in the file `trials`: a `check` that has to look into a file again, and the cases, run
only the blocks for which something is new. The [key](../compiler/cache/cached_trials.puck) is of what runs. That is the
machine code of all that the block reaches, as it was made and before it has a place, or in the interpreter its steps,
and with that the inputs, the way, the limits, what the processor and the system answer, and the digest of what tries
blocks. So a comment and a new name leave a block known, and so does a new `puckc` that makes the same code for it and
tries it the same way. A block that reaches the system, a counter of the processor or a question for the processor runs
each time, and `--cache-report` counts those. Of a program with a mistake nothing is kept. That a block was given up is
kept with the line where that was, so the counts are the same with the cache as without it.
The key does not have where the linker puts code, so what goes wrong only at some places is not found again for a block
that is known.

Which compiler a puckc is, for all that it caches, [the linker puts into it](../compiler/own_code.puck): the digest of
the whole program as it is without that. So a new puckc makes everything again. It proves, weighs and tries again only what
[its own code asks for](#what-is-kept-of-a-line). No command reads its
own file for it, since `puckc seed` can put another puckc in that place while one starts, and what the old one caches
would then count as made by the new one. So a copy, a link to it and one that was moved aside are the same compiler. A
file that somebody changes after the link still takes itself for what was linked, so change the sources and link again
instead.
A puckc that was linked by one without this knows no name for itself. It caches nothing, takes nothing that others cached,
and `check --each` does not start. What it links knows itself.

The linker also puts into a program a [digest of the code](../compiler/own_code.puck) of each part of the compiler that
is in it: what proves a line with `=>`, what prices its two sides, what proves a rule of the operators, what tries
blocks, what makes machine code and what makes WebAssembly. It is of the machine code of all that [this part reaches](../compiler/cache/code_reach.puck), as it
was linked, so no comment and no other name changes it, and another pass or back end does where it makes other code of
it. A puckc for another system or processor has other digests. The maker proves the lines with `=>` to rewrite by them,
so its digest changes with the prover's.
`link --cache-report` says of each part which modules its digest is of, by which chain of names each of them is reached,
and whether the puckc that links has the same one. A part for which not all code can be shown has no digest, and `link`
says why. What is kept of a line goes by two of these, what is kept of a rule by one, the runs of blocks by that of
what tries them, and all else that is cached by the whole puckc.

#### What is kept of a line

`check` proves each line with `=>` of an `identity` for every version of its function, or tries all inputs where these are
few, and tells one that nothing shows to hold. Then it weighs what the two sides cost. Both are cached in the file
`lines` for every command that decides lines: `check`, its cases too, `link`, `compose`, `build`, `run` and `ask --code`. Each has
a [key](../compiler/cache/cached_lines.puck) of its own:

- That a line holds goes by the code of the prover, by how hard it was told to look, by the code of both sides and of
  all that they reach, and by what the parameters can be. So another puckc takes it as long as its prover is the same.
- What the sides cost goes by that key, by the values whose range a use has to show, by which values of the line's code
  are its two sides, and by the code that prices, which has the passes, the back end and the linker as far as the price
  model reaches them. So a change there weighs every line again and proves none.

A line that does not hold is never cached, nor is a price that the model did not come to, and `puckc seed` proves and
weighs every line anew. `--cache-report` says how many lines and prices were taken and how many were made. Where a module
declares the `rules` of the operators, `check` proves each for every choice of types that it allows. That a rule holds
is cached in the same file, under a [key](../compiler/cache/cached_rules.puck) that has the code that decides a rule, the
line of the rule with its `when` and what was read from that line. So another puckc takes it as long as that code is
the same. A rule that does not hold is proved each time, `--cache-verify` proves every rule again, and `--cache-report`
says how many were known and how many were proved.
`puckc check src/std/maths/operatorrules.puck` does that for those of the compiler.

`link --reveals` lists each place of the program where a [secret](../../spec/secrets.md) becomes public, by the
function and the byte of its code that calls for it: `reveal` of a source is a call that stays one, so the list is
whole. `puckc ask <function> --code` shows that byte under its line.

With `link --isa upper` all code of the program is that of ISA 2, which `link` else leaves out: it makes one image for every
processor. Such a program begins with code of ISA 1 that asks for all that ISA 2 needs. Where
the processor or its system lacks something, it says what on stderr and ends with 1. So a program made by hand can run
the code that `check` tries for that target.

Whatever a check or a run begins to read has to become part of a key, or a save takes code that is wrong and no test of
the source finds it. `--cache-report` says how many files `check` has to look
into and which; of a `run`, `compose` or `link` it says what was taken and what was made, and of a `run` how long each
part took. `--cache-verify` takes nothing: `check` checks every file and a build makes every plan, program, proof and
function again, and either holds that against what was kept. It ends with 1 where that is something else: then a key
leaves something out. So a `run` with it that follows edits asks this of each save. `--cache-fault` shows that the
comparison works: it changes one byte of the first result that is compared, so the command has to say so and to end
with 1, and it says too if there was none to change.
What `check` learns of one file can bring back others that it knew, so it may read more than once. Where that does not
settle, which is a bug of `puckc`, it checks everything anew without the cache, tells what that finds, names the files that
did not settle and ends with 1. `--cache-unsettled` brings that about: it doubts one file that is known behind each reading
and keeps nothing of what it checked.
What comes out never hangs on how many threads there are: `puckc seed` makes the compiler once on several cores and once on one.

`puckc states` plays each world four times: as machine code, as both [forms](../../spec/web.md#4-modules) of
WebAssembly that became machine code again (WebReader), and as code for every x86-64
while the node goes back every few ticks and plays them once more, as it does [after a
fault](../../spec/plan.md#a-tick-that-fails). It plays
each [replay beside a world](../../spec/input.md#a-test-of-a-world) as machine code, and in the first three ways where
`--keep` writes, since otherwise OneWorld compares each tick of it in every form. It looks at what [a replay that somebody
watches](../../spec/input.md#what-a-watched-replay-may-leave) leaves in a store, and that none plays [without its
data](../../spec/input.md#data-of-a-replay). It then asks whether a world is
[one thing everywhere](../../spec/plan.md#2-one-world-everywhere) (OneWorld, alone with `--one`): one plan
for Windows, Linux and a page, the same [rules](../../spec/plan.md#the-rules) after an edit
that is undone and after new names that only the source has, other rules after an edit of what the world does, one chain
and state after each tick whatever the code is made for, saves that go on with other code, and the same budgets refused
everywhere. It also saves into worlds that `puckc run` plays, since no build and no world alone shows whether a run
outlives its edits. It starts itself with copies of `slice` and `harbor` under `out/saves`: two edits, a mistake that has
to be refused, and its mend. Then it ends the run as Ctrl+C does and has the worlds go on from their save.
A run that dies or hangs is told with its exit code and what it said last. With
`--guard` a read of what an earlier edit gave back ends it at once.

Whether every world has a plan for each system is asked first. Each world is made and played in processes of its own, so
that what it took of the system is given back before the next one: on Linux all of them in one process meet the limit
`vm.max_map_count`. Processes that need nothing of each other run side by side, as many as the cores hold or as
`--cores` says, and one that plays worlds keeps two cores, so that what runs on several threads is tried. What they say
comes in the same order every time. Each says it to a file under `out/states/said`, which a line near the end names,
and of a run that plays worlds only one that failed says it here as well. It says whether `--keep` wrote
[the states](../../spec/states.txt), and what was wrong stands once more at the very end, behind `In short:`. `puckc states
pinball` plays that world and its replays alone, and with `--keep` changes no line of another. Of what OneWorld asks it
tries what can be held to that world: its plan, its replays with an edit that is undone, saves that go on with other code
where it is one of those that are played so, and for `stroll` and `harbor` the edits that are tried with them. It names
what it did not compare, and runs neither a watched replay nor saves into a world that runs. So it is no substitute for
the whole before a push.

Before anything is composed or played it looks at the folders under `out/` that it will take files away in, and names
every one that holds files and no `puck-made`, as one that an older `puckc` left does. With UEFI it does not look.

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

A comparison stops at the first difference even if values later agree.
Without a field it names every field that differs, one in a line with its first place and how many more places do. It says
that two ways part there, and never which of them is right.

| Comparison | Compared |
|---|---|
| `why <path> --tick <number> --seed 7 --compare-seed 8`, or `--compare-path <path>` | Two histories, up to the first tick at which any field differs |
| `why <path> --replay <recording> --compare-run <dir>` | What the recording makes of the world, and the save in that run |
| `why <path> --out <run> --compare-run <other-dir>` | The last saves of two runs, which have to be of one tick. If both were made with `--record`, also the first tick at which they differ |

A save is all that a run keeps of its states, so between two saves the first tick is not known. `states` plays a recording
with each code and has a digest of every tick, so there it goes to the first tick that differs and names the fields.

Use `--compare-path abc` for a folder called `abc` and `--compare-seed abc` for the hexadecimal seed.

## Renaming

`rename`, `move` and `change` take paths with `--and` between programs. A module that the program needs from two files is [refused](#one-module-of-a-name).

The [reader](../compiler/whole/nametable.puck) says what each name stands for, without a proof, also in a module with a
mistake. So a mistake stops no rename: it writes the places of which it is sure, and lists those that it left because
nobody can say now what they stand for. Before anything is written, the new texts are read and
[held against](../compiler/whole/carrying.puck) the old ones: each name has to stand for the same thing, and nothing may
have a mistake that it had not before. `move` and `change` need the modules that name the declaration to be right, and
check what they edited with its blocks of tests. For `move` each item has to name the same things as before. `change`
writes also what is not right afterwards.

What the names of a file stand for is [kept](../compiler/whole/namebook.puck) in the cache, by its text and by what the
modules declare that it leads to, and goes along with a rename. So the next command reads only what changed.
`--cache-verify` reads all that it needs anew, and says where the cache was wrong.

Comments hold code too: what is indented or fenced in them, and what stands between backticks. The reader reads none
of it, so [a name in it](../compiler/whole/commentcode.puck) is written only where the comment says what it stands for:
behind a module's name, or behind a variable that the comment declares or a parameter of the function below it. Each
other place that can stand for the old name is listed to look at. A bare name in a module that declares one of that
name itself is listed as looked at and left. Nothing is said only where the text itself says that it stands for
something else: a label, a name behind another module or behind a value of another module's type, and the name of a
variable or a parameter outside of where the language lets one name it. `change` writes no call in a comment and lists
them. `move` writes the names behind the old module's name, and lists each bare name and method call whose meaning the
new home can change.

A random source and a script of a world that saves get their old name behind `from`, as a field does, since draws and
saves go by it.

A file that somebody else wrote since it was read stops all three. They write all files or none. Review references
outside `.puck` files separately. `rename` lists the lines of documents to look at where the old name stands behind a
backtick or behind its module's name, in each document that can mean it: one that names the module (`module Shop`,
`the Shop module`, or `Shop.` and a name that `Shop` declares), names or links to the module's file, or lies in a folder
on the way from that file to the root.

## Editing by name

`edit` changes declarations by their names, so nobody has to read or search a file for it. `ask` with `--source` shows
one declaration with its comment and its tests, below the line that an edit of it begins with:

    $ puckc ask Shop.price --source
    src/shop.puck:4
    === replace Shop.price 4f0c21ab
    /// What so many of them cost.
    export fn price(n: u32) -> u32 { return n / 2 }

`edit` reads such lines from standard input or from the file of `--edits`, each with its text below:

    puckc edit <<'end'
    === replace Shop.price 4f0c21ab
    export fn price(n: u32) -> u32 { return n / 3 }
    === add after Shop.price
    /// What they cost with the way.
    export fn sent(n: u32) -> u32 { return price(n = n) + 1 }
    === remove Till.old_price 91d2e07c
    end

| Line | |
|---|---|
| `=== replace Module.name <code>` | The text stands for the declaration. The comment and the tests that it leaves out stay. |
| `=== replace Module.name <code> whole` | The text stands for the comment and the tests too. |
| `=== remove Module.name <code>` | Takes the declaration with its comment and its tests away. |
| `=== add to Module` | Puts the text at the end of the module. |
| `=== add after Module.name`, `=== add before Module.name` | Puts it beside a declaration. |

The code is short for the text that `ask` showed. A declaration that somebody changed since has another one, so its edit
is refused, and the answer has the text and the code of now. What `edit` writes gets its new code in the answer, for the
next edit. A world or a node goes by its own name, and a block such as `tick` as `Shop.tick`.

One edit that cannot be made stops all: the answer names each of them, and no file changes. Otherwise the files are
formatted, a module that lists its imports gets those that the new text needs and loses those that only the
old one did, and all are written at once. Then the answer has the lines that differ and the mistakes that are new. Files
with new mistakes are written too, as `change` does, and the command ends with 1.

What was edited is checked with its tests, and so is each file that names a declaration whose head changed or that is
gone. Where only the body of a function is another one, the files that use it are not checked, and the answer says so.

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
  A jump goes on behind the question whose [answer it knows](../compiler/native/knownways.puck), but leads into no loop
  but at its first instruction.
- **Comparisons.** Reverse the branch on the original result. Opposite
  ordered relations are both false for NaN.
- **Constants.** Restrict constant folding to
  simulation calls. Node code can query the processor.
- **Several cores.** Split runs before inlining, so the
  function of a range is inlined and cached like any other. A pass that
  follows it may not assume that a `stack` buffer is untouched by a call that
  does not get its address: the context hands addresses on.
- **Addresses.** Fold narrower arithmetic into a 64-bit address only
  when it cannot wrap. Views may overlap. Preserve load order and the width of each read
  ([PIR §3.4](../../spec/pir.md#34-words-that-threads-share)). Read no byte
  the program does not. Only `lookup` proves a read stays in an
  immutable table.
- **Allocation.** A result can reuse a dying operand’s register, and so can
  a register that an instruction takes for itself. Check
  every operand and address still to be read before overwriting it.
  Include implicit writes to `rdx`. Check displacements after adding the
  frame offset and for each word of a multiword operand.
- **Flags.** A parallel move that zeros a register with `xor` can destroy
  a pending comparison or carry. Preserve both across moves.
