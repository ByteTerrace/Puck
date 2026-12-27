# The compiler

It takes modules, tells what is wrong with them, and makes programs of those that are right. Two stand here:

- **What `puckc` links** is in this folder and in those beside [`front`](front): checker, passes, provers, back ends and
  caches. The heads of its modules say what each is for.
- **`front`** reads modules anew and proves them, and makes steps of a processor from what it proved. No program is
  built with it. It takes the grammar, the ranges, the steps ([`Pir`](pir.puck)), their verifier and the interpreter
  from the modules beside it.

The rest of this page is about `front`: what its parts are and why they are cut as they are.

```text
source -> tokens -> tree -> MODULE -> CORE -> KNOWLEDGE -> mistakes
                                        |         |
                                        v         v
                                      VERSIONS: LOWERING -> PIR -> verifier -> interpreter
                                                                                   |
                                        ^------------ numbers of constants --------'
```

## One core

A body is read once, from the tree into [core](front/core.puck): the program as it was meant, in the types of its
source. Everything that is asked later is asked of that: what a number can be, what lies at a place, and which steps a
machine takes for it. No walk over the tree has a second idea of the flow, and none is needed for a new question.

What makes this small:

- **Numbers are exact.** A sum in core is the sum, however great. Only `wrap`, `saturate`, `round` and a *check* tie one
  to a type. A conversion that keeps a number is no step. So a rule about sums needs no case for a width, and a step
  that can go wrong says so beside itself.
- **What has to hold is a step.** `check within %i, %n` stands where the source indexes. The elaboration asks no range
  and writes a check wherever one could be needed. Whoever knows the numbers says which hold, and which stay as an
  `else`. What is left over is a mistake with its place.
- **A number that nobody checked is loose.** Whatever a step gives is loose unless [`Core.holds`](front/core.puck) says
  why it is one of its type, so an op that somebody adds asks for a check by itself. A loose number that is stored or
  handed on without one is a fault of the compiler, and told as such.
- **A struct is one value**, and so are a view, a `T?` and an enum. The single numbers in it (its *atoms*) are values
  only where somebody asks for one, so a struct of forty members of which two are read is one load and two atoms.
- **A place is a typed address.** A member and an element are found from the place that they lie in, so who may write
  what is read from the way to a place. Bytes are counted when a version is made, and not before.
- **A way can leave everything around it.** `leave` goes behind any construct that it stands in, with what that gives.
  `return`, `break`, an arm that ends and a check with an `else` are the same step.
- **Nothing is open by accident.** What a declaration leaves open (a type, a number, a block) stays open in core, and is
  checked there once for all that it can be. There are no copies of the check for each use.

## Who owns which truth

A truth has one owner, and everybody else asks it.

| Truth | Owner |
|---|---|
| What a type is made of, its bytes, whether zero is one of it, whether it hides a secret | [`Types`](front/types.puck), for a written type and for one that was closed alike. Who makes types has a [`Desk`](front/desks.puck) for it: the checker, and whoever makes versions |
| What a name means | [`Checking.meaning`](front/checking.puck): one thing in a whole module |
| In which order declarations are worked out | [`Ordering`](front/ordering.puck), from the names in them |
| What a number can be, and how two are to each other | [`Knowledge`](front/knowledge.puck): checks, code and messages ask the same facts |
| Where the `where` of a struct or a state is asked, and where it is known | [`Keeping`](front/keeping.puck) |
| How wide a number is worked out, or that none is wide enough | [`Widths`](front/widths.puck), for the check and the code alike |
| Which failed check gets which words | [`Proving`](front/proving.puck) |
| Which type of the machine a number takes, and of which pieces a value is | [`Lowered`](front/lowered.puck) |
| Which functions call each other, how deep that goes, and which calls are counted | [`Cycles`](front/cycles.puck) |
| Which word of its source a block draws next | [`Chances`](front/chances.puck) |
| Which functions a program has, and what each is called | [`Versions`](front/versions.puck) |
| Which modules of the library the language leans on | [`Relied`](front/relied.puck) |

When memory ends, what a function may do and where a secret flows have no owner in `front`, and it says nothing of them.
What the [refused cases](../../cases/README.md) expect of these is told by the checker beside it.

## Knowledge

`Knowledge` walks the core of a function in the order in which it runs. [`Relations`](front/relations.puck) keeps a
range for each number, and sums of several that are at most 0. [`Contents`](front/contents.puck) keeps what the last
write left at a place.

A difference is looked for when somebody asks, backwards from the question, and not worked out for all pairs. A sum of
more than two is decided by taking one number after another out of the inequalities, with whole numbers and so with
divisibility.

What memory holds is known by the place, not by the pointer. A write through one root ends what is known behind all
others that it could lead to. A module that works with addresses knows only of room that its functions made and gave to
nobody.

**A fact ends with its way.** The walk marks where it stands, and goes back to that mark behind each way. A log of every
write is undone for this. The same holds for a *trial* of a loop: the walk guesses what each turn keeps, walks the turn,
and drops the guesses that did not hold. Only a walk whose guesses all held says anything. What a trial found out about
its loop is a row of that turn, no trial writes a result, and what it learned of numbers and places is gone with it.

One fact too many here is a false proof, and nobody sees it. So the rule is also a check. `is_checked` in
[`Reading`](front/reading.puck) takes a digest of all tables at each mark, and compares behind each way back. What is
left out of a digest stands beside it by name, with the reason. A new table goes into the log and the digest, or on that
list.

A proof is kept under the sums that it was asked with, and not under a hash of them: small numbers meet in a hash of 64
bits. A walk that ends before it is through proves nothing, and is told as a fault of the compiler.

## Open code and versions

A function that leaves a type, a number or a block open is checked in core and has no code by itself. A program begins
with its roots, and each call that is reached asks for a version: the function, the types that it is called with, and
the blocks that it is handed. The walk that proves a function runs again for each version, since more is known once its
types are.

A block that a call hands over is a function with a name of its own, `total'block1`. It takes what it reads of the
function around it, and takes and gives what it changes there. Whoever is handed the block takes the same along and
hands it to each call. So a block can be handed on, also by a function that calls itself, and whether one goes into the
other is a question of price for the passes.

[`Filling`](front/filling.puck) puts the types of a version into its core. A type that is left open is one number of
whatever holds it, and a struct in its place is several, so the numbers behind it move, and the facts of a `where` with
them. What comes of it is the core that somebody would have written for these types.

Tables and texts are written when code first names them. A text is called by a digest of its bytes, a version by its
place among those of its function. What a function does (its effects) is closed over calls at the end.

## Constants

A constant is an expression as any other, and what it comes to is kept as numbers. What is no number by itself runs while
the module is checked ([`Running`](front/running.puck)):

- A call whose arguments are known runs where it stands. What it gives is a known number from there on, so every rule that
  asks for one is right about it, and nothing has to be proved of what the function might have given.
- A block with a loop runs as a whole once it is written. What it asks is proved as in any function.

[`Machines`](front/machines.puck) makes the code by the way that a program takes, and has the interpreter run it with all
of its claims. [`Ordering`](front/ordering.puck) sees to it that the bodies are there: those of what a constant calls,
and those of all functions in a table through which one of these calls. Where a function has no code since a mistake in it
was told, the constant is broken and nothing more is said.

## From core to steps

[`Lowering`](front/lowering.puck) writes [PIR](../../spec/pir.md), typed steps in regions, in the linked form that the
passes work on ([`Edited`](edited.puck)). What was proved is not asked again, and what is never reached has no code.

- **Numbers.** A number has the type of its kind where it is known to be one of that. One that may lie outside, as a sum
  on the way to a quotient, takes the least type of 32, 64 or 128 bits that has all that it can be, or as many words as
  that needs. Where only low bits are read, a wrapping step gives them. No number is cut to the widest type there is:
  [`Widths`](front/widths.puck) finds the width, or says that there is none, and then the source is refused.
  [`Counting`](front/counting.puck) has the steps for numbers, and [`LongNumbers`](front/longnumbers.puck) those for
  numbers of several words.
- **Values of several numbers are their pieces**, one behind the other. What holds one of several things is the words
  that it takes in memory. A place is an address and a distance, and has bytes only from here on.
- **Ways.** If one way alone goes on behind a construct, what comes behind is written into that way, so an early return
  costs one comparison. Else the ways meet in a *join*: each says where it goes and with which values, and a number says
  which one it was if they part again. A rest that ends soon is written for each way.
- **Loops** are asked at their end whether they turn again, and once in front for the first turn.
- **A value that is read behind a construct** goes along on each way that leads there. In core the reader only names it.
- **Much memory at once** is written by [`Storing`](front/storing.puck): what is short step by step, and what is long or
  not known as a loop.
- **A script** is one function. It ends at each `wait`, and goes in at the one where it stands: a construct around that
  is entered with what the state kept of its variables, and nothing else is known there.
- **A tick** finds its number, its inputs and the words that it draws behind one address, which
  [`Ticking`](front/ticking.puck) reads. A test that plays a tick fills that room by itself.

The interpreter refuses a `prove` that is false, and a sum that does not fit and does not say so. What `front` claims in
the code is asked a second time there.

## The machine level

[PIR](../../spec/pir.md) is the form of the machine level, with a text that people and tests read and write. It has no
open types and no blocks that are handed over. The interpreter runs it, and the provers of rewrite rules speak of it.

Plain loads and stores of words that threads share have no order. Order comes from `store_release`, `load_acquire` and
the atomic steps, which acquire and release and have one order among themselves. A failed exchange only acquires.

## Mistakes

A mistake is told where it is met, with a code, a place, a sentence and where possible a fix. What it is about is
*broken* from there on, and nothing is told of what only follows from that. So one function can tell several mistakes,
and nobody asks whether something went wrong before.

## Memory

All rows of a module are in lists of their own and name each other by numbers. A module that is read stays as it is, and
others read its rows where they are. Types and names have numbers in one table of the process, whichever is entered
first: nothing that is written out depends on those numbers. What lasts as long as one function is in an arena that
begins anew with the next one, so what a walk found is read before the next walk.

## Tests

Tests stand beside the code. The [cases](../../cases) are programs with their verdict, and `puckc explain` shows one for
each code. `front` is held to the checker beside it on all of them, by code and line. Where the two differ, the
[language reference](../../spec/lang.md) decides.
