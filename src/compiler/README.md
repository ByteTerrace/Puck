# The compiler

It takes modules, tells what is wrong with them, and makes programs of those that are right. This page says what its
parts are and why they are cut as they are. The heads of the modules say the rest.

```text
source -> tokens -> tree -> MODULE -> CORE -> KNOWLEDGE -> mistakes
                                        |         |
                                        |         +-> lifetimes, effects, secrets
                                        v
                                   VERSIONS -> PIR -> passes -> bytes of a processor
```

## One core

A body is read once, from the tree into [core](front/core.puck): the program as it was meant, in the types of its
source. Everything that is asked later is asked of that: what a number can be, where a view leads, what has ended, what
a function may do, what is secret, and which steps a machine takes for it. No walk over the tree has a second idea of
the flow, and none is needed for a new question.

What makes this small:

- **Numbers are exact.** A sum in core is the sum, however great. Only `wrap`, `saturate`, `round` and a *check* tie one
  to a type. A conversion that keeps a number is no step. So a rule about sums needs no case for a width, and a step
  that can go wrong says so beside itself.
- **What has to hold is a step.** `check within %i, %n` stands where the source indexes. The elaboration asks no range
  and writes a check wherever one could be needed. Whoever knows the numbers says which hold, and which stay as an
  `else`. What is left over is a mistake with its place.
- **A struct is one value**, and so are a view, a `T?` and an enum. The single numbers in it (its *atoms*) are values only
  where somebody asks for one, so a struct of forty members of which two are read is one load and two atoms.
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
| What a type is made of, how many bytes it has, whether zero is one of it, whether it hides a secret | [`Types`](front/types.puck), for a written type and for one that was closed alike |
| What a name means | [`Checking.meaning`](front/checking.puck): one thing in a whole module |
| In which order declarations are worked out | [`Ordering`](front/ordering.puck), from the names in them |
| What a number can be, and how two are to each other | `Knowledge`: the checks, the code and the message ask the same facts |
| Where memory comes from, when it ends, what a function keeps | `Lifetimes`, on the places of core |
| What a function may do | `Effects`, closed over calls |
| What is secret | the declared type of each atom and place |
| Which steps may pass each other | `Orders`: one function of two steps and the effect of their function |
| What a processor needs | `Processors`: one row for each |
| Which modules of the library the language leans on | [`Relied`](front/relied.puck) |

Secrets have two guards that do not lean on each other. The front end reads the declared types and refuses a branch, an
index or a division by one. The check of the finished bytes starts from the declared types of the functions again, and
not from what the front end wrote, and follows the numbers through the instructions.

## Knowledge

`Knowledge` walks the core of a function in the order in which it runs. It keeps a range for each number, differences
between two (`low + gap <= high`), sums over several, and what the last write left at a place. A fact that a way brings
along ends with that way: the walk notes what it changed and takes it back.

A difference is looked for when somebody asks, backwards from the question, and not worked out for all pairs. A sum of
more than two is decided by taking one number after another out of the inequalities, with whole numbers and so with
divisibility. A loop is walked with a guess: what a turn adds says how a number moves, and the guess stands if a turn
keeps it.

What memory holds is known by the place, not by the pointer. A write through one root ends what is known behind all
others that it could lead to. A module that works with addresses knows nothing of memory.

The same walk writes the code of a version. So the machine gets what was proved, and nothing is proved twice.

## Open code and versions

A function that leaves a type, a number or a block open is checked in core and has no code by itself. A version is what
the walk makes of its core once the types are put in and the blocks are named. A program begins with its roots, and each
call that is reached asks for a version. A version is kept under a digest of the core that it was made from, of what the
types are and of the facts of what it calls. A save therefore costs the functions that changed.

## The machine level

[PIR](../../spec/pir.md) is the form of the machine level: typed steps in regions, with a text that people and tests read
and write. It has no open types and no blocks that are handed over. The passes work on it, the interpreter runs it, and
the provers of rewrite rules speak of it.

A back end is what is behind one row of `Processors`: how to make the bytes of a function, how a call from outside comes
in and goes out, how a program starts on each system, how a distance is put into a place, what its text looks like and
who runs its bytes for a trial. Whoever adds a processor writes that row and the files behind it. A system is a row too:
how a program starts, ends and finds what it calls.

Plain loads and stores of words that threads share have no order. Order comes from `store_release`, `load_acquire` and
the atomic steps, which acquire and release and have one order among themselves. A failed exchange only acquires.
`Orders` says this in one place, and every pass that moves a step past another one asks there.

## Mistakes

A mistake is told where it is met, with a code, a place, a sentence and where possible a fix. What it is about is
*broken* from there on, and nothing is told of what only follows from that. So one function can tell several mistakes,
and nobody asks whether something went wrong before.

## Memory and threads

All rows of a module are in lists of their own and name each other by numbers. A module that is read stays as it is, and
others read its rows where they are. Types and names have numbers in one table of the process, whichever thread enters
them first: nothing that is written out depends on those numbers. What lasts as long as one function is in an arena that
begins anew with the next one.

## Tests

Tests stand beside the code. The [cases](../../cases) are programs with their verdict, and `puckc explain` shows one for
each code. The interpreter, both levels of x86-64 and WebAssembly run every example and property and have to agree.
