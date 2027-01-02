# Fuzz: drawn programs

`fuzz` makes programs by chance, each with the answer that it has to give, and
tries a compiler with them. The [entry](fuzz.puck) is a program of its own.
It starts `puckc` through the [host](../../src/host/README.md). With `--platform web` that runs each program as WebAssembly too, and
with `--passes` the interpreter runs what the [passes](../../src/puckc/README.md) make of it, and the processor what is
written. Take it before a merge.

    fuzz <kind> [--seed <s>] [--count <n> | --only <k>] [--puckc <path> [--platform web] [--passes]] [--out <dir>] [--shrink [--tries <n>]]

| Kind | What its programs do |
|---|---|
| `structs` | Copy, change, swap, choose and lend whole structs of many shapes, in rows, optional and in enums |
| `blocks` | Hand large structs through functions of this and another module that leave the type open |
| `turns` | Carry three or four structs of mostly 48 to 128 bytes, of words or of numbers and vectors that differ in width, through loops, with swaps, moves by one member, branches and calls |
| `machines` | Interpret the code of small machines: a `match` with up to 100 arms over an enum or numbers in a loop, or a chain of as many questions, a number for each operation by a second `match` or a table of functions, an operation that a table of constants has, questions that ask in turns for that and for the number itself or for what another table has, flags, and shifts by unknown counts |
| `bitops` | Set, clear and ask single bits, and cut masks and fields, of 8 to 256 bits |
| `pressed` | Shift wide numbers often in loops, so that registers are short |
| `checked` | Add, subtract and multiply numbers of 8 to 128 bits that may not fit their type, also in the arms of a `match` or the ways of an `if` with one `else` behind all |
| `widecmp` | Compare wide numbers with each other and with constants |
| `edges` | Ask whole and fixed-point numbers at the ends of the ranges that they have, one question behind the other, in branches and loops |
| `choices` | Have a `match` or an `if` inside sums and products, whose ways can fail, with one `else` around it all. Each says the same in both spellings |
| `steps` | Work out exact formulas of `fixed64` and `unit64` that round once: quotients, roots, limits, choices, `round`, `floor`, `wrap`, vectors, loops over rows. The numbers lie between two steps and at the ends. A quotient or a root of `unit64` is written with `sat`, between numbers that keep it within its type, or plainly with no such numbers: `R007` is right there too, and else the whole number is. A formula of `unit64` also goes to a name with a type or without one, to `s += ...` or to an argument, and a formula of `fixed64` goes on with that: a written type stops at its ends, and for a name without one `R001` or the whole number is right. A formula of numbers is also written as a lane of one of pairs, by `.x`, `.y` or an index, and is the same number. About one program in 9,000 is refused with `R016`, or with `T032` where two conditions together prove that a divisor is not 0 |
| `rows` | Go over views of 0 to 200 elements in larger buffers, and in one of seven programs of up to 2,400: look for something, count, copy and move, by loops of their own and by `Views`, `Lists`, `Queues` and `BitWords`; add, limit and multiply numbers with and without a sign, under one condition or two; shift and turn them by a count of their own, turn their bytes and bits round, halve sums, divide by constants, take roots, count the zeros in front, and fold a view by `&`, `\|` and `^`; read and store at places that a turn makes, such as `i % 7`, `(i >> 1) & 15` or `6 - i % 7`, from the same view, the other one or a row on the stack; take one of a few numbers by the lowest bits of the turn, such as `if (i & 3) == 1 then 5 else 9`; fill, add up and join rows of every other width, by low bits, by the nearest number of the type, or by a choice. In half of them a `property` hands the same functions views at either end of a page |
| `shared` | Hand functions two references and three views that may lead to the same memory: read, write, copy, call and loop by both names, with stores on one side of a branch; write one place in each turn of a loop; read rows of the frame through a view that was chosen, joined, or given back by a call; read numbers of one width and write another over two parts of the same bytes. One in five asks an arena, a reserve or a heap for a block in place of another one, longer or shorter, and then [reads a view of the old one](roomprograms.puck): behind one that can be shorter the line says `E019`, and the check has to say so |
| `fields` | Do one thing to all fields of a struct or to the words of a `u256`, or to all fields but one another way, by loops over up to 130 elements of rows that often lie over each other; a turn has up to three such statements, and a later one mostly reads what the one before it stored. Some numbers differ from field to field, and some structs hold each field below a limit of its own, which its type says or not. About one program in 2,500 is refused with `R011` |
| `orders` | Do up to five things a turn, one after the other, to three rows of numbers or of structs, over up to 300 elements: store a whole element, one field or each field, some only where a number is odd, made of what the rows hold at that moment and of numbers, which can be another one in each field. Rows often lie over each other, and in some loops one goes back while the others go on |
| `closing` | Go up with one count and down with another, of 8 to 64 bits, until they meet, over two rows that often lie over each other. They begin anywhere: at the ends of a row, around each other, at the ends of their type. The question adds something to one of them, and it and the steps go over an end by `wrap`, stay there by `sat`, or are plain |
| `floats` | Compare floating-point numbers, vectors of them and whole numbers, join that by `and`, `or` and `not`, and choose numbers, lanes and branches by it. Names of truth values are asked again and again, also in questions that stand in each other with nothing between, and some numbers are none. All of them are halves, and nothing is worked out with them |
| `beliefs` | Rest on what the checker believes: a bound on one lane or on all, a `where` over two to four members, defaults at the ends of types of 8 to 256 bits, enums whose cases carry the same type or others, as defaults and in tables, and counts just past a power of two. About one in five breaks one limit and says `// Must be refused:`, with the code if one is known. A compiler that takes it is wrong, whatever another one says |
| `chained` | Hand one block on through up to five steps, which let it grow, cut it, give it on as it is, or do two of these at once or one only sometimes, by functions and in lines of their own, over an arena, a reserve and a heap. Then one view from along the chain is read, most often the first. A block that grows in an arena or a reserve leaves the views before it, and all else ends them: that line says `E019`. A program has twelve chains, so `check --each` tells of each by its line, while the rate of `fuzz` counts programs |
| `positions` | Ask a question of each of 8 to 64 elements and take the answers as the bits of a word, for whole numbers of 8 to 64 bits: comparisons, tables, sums that are cut, held or exact in a wider type, bits, choices, and elements further on in the row. The rows hold the numbers of the question and those beside them. Of 259 such functions, 187 had code that takes the word from lanes. The rest are asked one after the other or need no row |
| `resets` | Hand a struct on to functions that reset an arena, set a member anew, empty it or return early, each on a condition of its own, and that call each other and may say which way they went. Then read a member, or a view that was held, which is over if one way leads there. No program is run. An arena can give back to a mark that was taken before, and a call can stand in a loop or in a block that a function runs never, once, twice or on a condition |
| `lent` | Lend memory to an arena, buffer, supply, reserve, shortage or a source of their own, and write it by its first name: under a block of the allocator, ahead of the first one, or in a block of code that runs again |
| `twice` | Take from one arena and give back to it by two names in one call, up to three calls deep, all of it or back to a mark |
| `outlived` | Open something that stays, or one of several in a row, on an arena of a function, a block, a turn or a run of a block |
| `again` | Run a block of code that reads what it was given and gives it back, once or more than once, all of it or back to a mark |
| `dirty` | Lend an allocator memory that has other bytes in it, by the program or by another arena. Which code is due is open, so any counts |
| `freed` | Free, grow or cut one block of a heap, or free it twice, and read it by its name, by another, or by a second one in a call |
| `referred` | Hand a struct by reference to a function that shows what was given back: a block or a list behind a reset, a view of a list that grew, a block that was freed |
| `addressed` | The programs of `referred`, one by one, where the function is handed the address of the struct as a number |
| `ranges` | Work small whole numbers out on several ways, behind questions, early returns and loops, in variables of several types, in members and through calls with a `where`. Three in four programs then claim something of one that is false by one at an end, and the others compare what they give for every input. Two in five programs work [`fixed64` numbers](fixedprograms.puck) out instead, by formulas with `unit64` and whole numbers, roots and quotients. There a false claim is false for a call that was tried, and a true one follows from the ranges of the parts |

## A model that shares a fault with the compiler

The model that knows the right answer is written in Puck, so `puckc` compiles it.
A fault of the compiler could make both wrong in the same way, and the program would
pass. No reader can see that from the code. Three things stand against it:

1. Build `fuzz` with the seed of `main`, and try another head with it.
2. No model does wide arithmetic. That of whole structs [moves cells](wholeprograms.puck),
   and each cell holds the number of a drawn literal. That of [numbers](numberprograms.puck)
   works on [32-bit words](widenumbers.puck) in plain steps. That of [machines](machineprograms.puck)
   adds and shifts one bit after the other, and works no flag out in a way that the programs have.
3. Answers of Python stay as examples of those steps.

A truth that runs the text of a drawn program itself, instead of drawing the answer along with it, is not written in
Puck. It is worth something because it is not the compiler, and an interpreter in Puck would be made by the compiler
that it judges.

## Programs that have to be refused

A program that runs and gives the right number says nothing of a check that is missing. So `beliefs` breaks a limit on
purpose: it asks another lane than the one that it reads, lets one more through, or leaves a question out. The rule
decides there and not the other compiler, since both can lack the same check.

The kinds from `lent` to `addressed`, without `ranges`, break a promise of memory in one of two programs, and say only
that some line has to be refused with `E011` or `E019`. Which one is the compiler's to choose: the write, the call that
hands both names over, or the read. The other half keeps the promise by nearly the same lines, has to be taken and has
to run right.
Of `resets` about one program in ten is right and refused, mostly by a function that says how it ended or by
a loop or a block whose turns are not counted.
Of `ranges` about one program in 200 is right and refused, by a product or a quotient that is asked
again behind a question.

The heap of `freed` is one of the program, since a real one needs the system.

## Kinds that find much today

Each of these draws a wrong program about half of the time. Of 100 programs of seed 1 the seed of `puckc` from 1 January 2027
took nearly every wrong one: 52 of `lent`, 42 of `twice`, 51 of `outlived`, 15 of `again`, 52 of `dirty` and 52 of `addressed`.
That is known, so a find there is none that is new. In `addressed` an `unsafe` stands in front of what is wrong, which may have
to answer for it. `freed`, `referred`, `positions` and `ranges` had none wrong, and `resets` and `chained` had 7 and 3, most of
them right programs that are refused.

## Decisions

All that chance settles is one [list of decisions](../../src/std/trials/decisions.puck), and 0 is always the
simplest choice. The same seed gives the same bytes on each system. `fuzz` prints a
digest of all programs, so that two machines can compare.

`--shrink` [leaves decisions out](../../src/std/trials/smaller.puck) or lowers them, and draws the program
again. It keeps what fails with the same message. Two faults with one message can
change places while it works, so try the small program on the compiler that you mean.

A change to a kind gives other programs for the same seed. Keep a program that found
a fault as a file in [cases](../../cases), not as a seed and a number.
For `rows` one more shape is such a change for every seed, since each program draws its
first shape among all of them: the six for rows of two widths and the six for more of sets moved
all seeds from before 27 December 2026. A program begins at one of the first 128 shapes, of which
there are 118. Raise that limit in `draw_row` with the 129th, or the rest come only where none
before them fits.

## Code that runs

The example calls a function with literals, and the compiler can work out the answer
from these and leave no code to try. So three in four programs call it through a
function that calls itself, which stays a call. Before that, a wrong instruction in a
small function never ran.

`right alone, but not among the others` is no wrong answer: the compiler stopped on that
file. Look first whether the system ended it for want of memory. Each run has four
workers, and at the first use of a compiler in a folder each one settles the lines of
the library with `=>`.

## Build it

    bootstrap/seed/puckc link tools/fuzz --platform linux --out-file out/fuzz/fuzz

For Windows take `--platform windows` and `out/fuzz/fuzz.exe`.
To check it, give `check` the same paths, and `src/system/*.puck` with
`src/system/linux` or `src/system/win` besides, which `link` finds by itself.

## Try the kinds themselves

For a fixed batch checked with `--puckc`, the find rate counts programs with unexpected outcomes.
Several programs can expose the same fault. The [95% interval](../../src/std/maths/binomial.puck)
estimates finds per million draws of this kind if draws are independent and the compiler stays the same.
Choose the batch size before looking at the results. Replaying the seed adds no evidence.
The report omits the interval for `--only`, empty batches, incomplete individual checks and failures
that occur only in the batch.

A kind that finds nothing may only be blind. Mutate a copy of the compiler,
build it and check whether the generator exposes the fault. If it does not, either
the kind cannot reach the place and needs a wider draw, or no program can see the
mistake. The first find of `blocks` came from such a wider draw: three structs that
go around in a circle made machine code write over its return address. Thousands of
programs from older generators in Python had not found it.

These mistakes in [the blocks of structs](../../src/compiler/blocks.puck) show what the kinds
for structs reach:

| Mutation | Found |
|---|---|
| A part of a block is taken for another one, or the block is kept or shared too long | Yes |
| `is_there` does not ask whether the other side of a branch still reads the block | Seldom, by `blocks`: 2 of 1,500 programs |
| The end of a turn writes a block while an address that a branch chose may still lead to it | By `turns`: 111 of 3,000 |
| It writes a block while a struct moved by one member is still read from it | By `turns`: 4 of 3,000 |
| It looks for the first write on one side of a branch only | By `turns`: 11 of 3,000 |
| `is_late` does not ask whether something behind the first write reads what lay there | Seldom, by `turns`: 5 of 12,000 |
| It does not ask what the other side of a later branch reads (`is_over` in `is_late`) | Seldom, by `turns`: 1 of 3,000 |
| `is_there` does not ask whether a branch chose the block (`goes_on`) | Not decided: the code differs, and no wrong value is known |

A struct mixed member by member from two others, which a place that holds one of them takes in a
short loop, is drawn often for the same reason: the gaps between the members of the one were
filled from it. `turns` came upon that once in 6,000 programs, and shows it 21 times in 12,000
since it draws the whole shape.

In [the common ends of blocks](../../src/compiler/tails.puck) `machines` finds two: `common`
joins them though a jump in them still asks for flags, or though they call different
functions or read different tables. The second one it finds only since its arms call and
read tables.

No generator has caught three other mutations in or near that code so far. They are `Flags.by_carry` without
its question about the greatest number, a `select` that counts as keeping the carry, and a
head of a loop that no longer ends code which nothing reaches. The whole compiler comes out
in the same bytes with each, so the shape does not occur there. Whether another program can go
wrong is not known.

`bitops` finds the three mistakes of numbers of which only the lowest bits are wanted, in 3,000
programs each: a sum with 0 that becomes a copy 32 times, a sum of fewer bits that is done in the
wider place it goes back to 134 times, and a question about shared bits that asks for those above
the cut too 41 times. `checked` finds the last one 38 times and the first one once.

`edges` finds these in [what holds where](../../src/compiler/facts.puck), here in 9,000 programs:

| Mutation | Found |
|---|---|
| `!=` makes the number less whose least one is no greater, not whose greatest one is | 819 |
| Both sides of an `or` count as true | 97 |
| A loop learns what it asks before it goes on, though it need not hold in the first turn | 18 |
| `!=` says that one lies two below the other | 17 |
| `!=` takes a number with a sign for one without | 16 |
| A loop learns that of a limit which the turn changes | Seldom: 2 |

[A case](../../cases/goes-on.puck) keeps the two about loops, which no other one saw.

`rows` finds these in several turns at once and in
what says that turns are free of each other, here in 3,000 programs:

| Mutation | Found |
|---|---|
| The last whole block of a loop that may leave, or that moves numbers, ends one past the end | 1,076 |
| That block is left out where one turn is left | 234 |
| Its lanes that leave are told wrongly | 315 |
| A move writes before it has read the last block | 316 |
| Turns that go down have their block one element too low | 253 |
| The bits of one word in four are not counted | 176 |
| No turn counts as reading what an earlier one wrote | 293 |
| The distance between the two is asked one turn too short | 121 |

The last one passed every other trial, and [a case](../../cases/sum-of-the-turn-before.puck) keeps it. A
view lies between numbers that would change the answer, and in one of four programs at the
end of its buffer. A read past the end that changes nothing is not seen: no page behind
the buffer is missing.

Loops of 64 bytes do their last turns under a mask. Of mistakes in those `rows` finds, in 3,000 programs:

| Mutation | Found |
|---|---|
| The mask has a lane too many | 2,452 |
| The last turns go without a mask | 2,359 |
| The mask has a lane too few | 1,955 |
| An `else` in a condition forgets the `if` around it | 442 |
| Numbers that are kept store one lane more | 82 |
| A lane that is left out becomes 0 and does not keep what it had | 68 |

The long views are there for the loops that do several blocks a turn, which begin at 128 to 2,048 elements. Of mistakes
in those, and in the lanes that shift by counts of their own, `rows` finds in 3,000 programs:

| Mutation | Found |
|---|---|
| Several blocks go on one block past the end | 215 |
| Of four blocks a turn the fourth does what the third did | 143 |
| Bytes turn round within 8, not within the 16 of a lane | 97 |
| A table that turns bits round has two of them wrong | 53 |
| What the second register gathered is lost | 41 |
| Numbers turn the other way | 33 |
| Without an instruction that turns numbers, their two shifts do not add up to a turn | 17 |
| Half of a sum and 1 is rounded down | 17 |
| A shift down of a number below 0 brings in zeros | 17 |
| A quotient of numbers with a sign is rounded down | 36 |
| A factor past the end of its lane counts as less than zero, and nothing sets that right | 22 |
| The factor of a division is one too small | 8 |
| A division takes a factor that is right for most numbers only | 5 |
| The place where a store goes on lies one block too low | 7 |
| Of several blocks only the last one is asked whether the loop ends | Seldom: 3 |

Places like `i % 7` came in after a loop over `a[t % 3]` had taken the remainder of its first turn for a number known
before the loop, and read on from there. In 3,000 programs `rows` finds that in 143 and 150, at two seeds, as a read
outside all memory or as a wrong number. With `--platform web` it finds 146 and 155: the WebAssembly was one that a browser would
refuse.

Half of `rows` and about one in seven of `shared` include a `property` over a page. Each view made from
a pointer there has its own `unsafe` scope. Those runs exercise accesses at both ends of memory.

`shared` finds these in what memory holds, here in 6,000 programs:

| Mutation | Found |
|---|---|
| A store by another name that may lead to the same place forgets nothing | 443 |
| What one side of a branch left is taken for both | 25 |
| A call forgets nothing | 15 |
| A store that went into one side of a branch forgets only its own place | 5 |
| Of two places that share a part, neither forgets the other | Seldom: 1 |
| A call in a loop does not count for the turns after it | Seldom: 2 in one draw, none in the next |
| A store under a mask forgets nothing, or counts as whole | No |
| A loop that writes by both names keeps what it held | No |
| A read goes in front of a loop that may have no turn | No: it shows only where a page is missing |

In 6,000 programs `shared` finds these in what a loop holds in a register:

| Mutation | Found |
|---|---|
| The store behind the loop is left out | 256 |
| Two addresses never lead to the same place | 216 |
| What the two sides of a branch leave changes places | 80 |
| The second side of a branch goes on from what the first one left | 77 |
| Nobody asks whether two of the held places are one | 67 |
| A place is held though a call stands in the loop | 10 |
| Of a row that is gone over downwards, the wrong end is asked for | 9 |
| The last element does not count where it is asked whether a row lies apart | Seldom: 3 |
| An address is read in front of the loop though a turn writes it | Seldom: 2. `turns` finds 437 in 3,000 |
| A place is held though no turn may come to it | Seldom: 1, where a view has no memory |
| A place is held though something reads or writes a part of it, or a limit of an index is taken for one less | No |

Loops of lanes over two rows of different widths have to ask whether these are apart.
Of 553 that `shared` drew in 900 programs, 359 had lanes, and it finds these there:

| Mutation | Found |
|---|---|
| Each row ends as if its numbers were one byte wide | 8 in 900 |
| The last number of a row does not count | Seldom: 1 in 3,900 |

A function that gives its frame back too early reads below the stack pointer. What lies there is nearly always
whole, so such a program gives what it should. It takes something that writes there: under a program that overwrites
1 KiB below the stack pointer before each instruction, about one in 30 programs of `shared` was wrong with a compiler that
had this fault, and none without.

`fields` found that a statement read a place as it was before the one in front of it stored there: in some 90 of
12,000 programs, and never while a turn had only one statement. In 6,000 programs it finds these in
loops over neighbours:

| Mutation | Found |
|---|---|
| The loop has one turn too few | 759 |
| Nobody asks whether the rows lie over each other | 140 |
| Two numbers count as the same | 126 |
| Another field counts as the neighbour | 103 |
| Of a row, only whether its first access writes is known | 60 |
| Another row counts as the same one | 41 |
| Another operation counts as the same | 28 |
| A row ends one number too early, or begins at the last field that is touched | No: here rows lie over each other by whole elements |

Where each field has a number of its own, lanes take one for each lane, and a loop chooses them by the lowest bits of its
turn. In 3,000 programs of one seed `fields` finds the first two and the last one, and `rows` the others, here at two
seeds:

| Mutation | Found |
|---|---|
| The numbers of two neighbours change places | 67 |
| A field without a mask beside others that have one keeps only its lowest bit | 6 |
| The last block begins sooner, and its turns count from there | 14 and 8 |
| The mask of the last turns begins at any of them | 11 and 12 |
| A value of the first neighbour stands for that of all | Seldom: 1, and none at another seed |
| What is claimed of the first field is taken for all | No: nothing was found that reads it in such a loop |

`closing` was made after a pass counted the turns of such a loop in front of it and was wrong where `wrap(i + 5)` went
over the end. It found that the same pass took `sat(j -= 1)` for a step that always goes on: 135 of 12,000 programs were
wrong, about half of them for the one and half for the other. A place that the checker may not know to be an element is
asked for by one `if` around its statement, since a loop goes in lanes only where most need no question.

In 6,000 programs it finds these in counts that close in:

| Mutation | Found |
|---|---|
| What the question adds to the count that goes down is left out | 586 |
| What it adds to the one that goes up is left out | 520 |
| One turn less where the loop goes on while both are equal | 143 |
| A step by two counts as one by one | 6 |

`floats` was made after a comparison of floating-point numbers left standing what was known of the flags in front of it:
`if a and x == y` and then `z == w and a` jumped by the second comparison in the place of `a`. In 1,500 programs it
finds that in 15 and 16, at two seeds. Without questions in each other it found none.

`orders` was made after a load behind a store read the old number, in two passes at once, and `fields` had one statement a
turn then. In 3,000 programs it finds:

| Mutation | Found |
|---|---|
| A turn made again for one neighbour loads before it stores, whatever stood in front of the load | 45 |
| A row held back for its first two blocks, and a load behind a store through a mask overlooked | 5 |
| A field stored twice in a turn counts as a neighbour of another one | 1 |
| What a row that goes back had is mixed with its lanes the wrong way round | 6 and 12 |
| Two addresses into one buffer are not asked about, or a row is touched outside of the neighbours that a turn stores | No |

It does not move elements together into a row, and all rows of a loop have the same size.

`positions` was made after a look-up in some turns claimed for all lanes what held in these. It found another fault, in 8
of 1,900 programs: `~b` of an unsigned element turned all bits of a lane that is wider than the element, as the lanes of
a block shorter than a vector are. It has no rows of `bool` or `fixed64`, no loop of its own that gathers the bits, and
one such question to a function.

`resets` was made after the memory check refused a right read behind a function that returns early or sets a member anew. In
700 programs with 2,550 wrong reads it found that the same join takes 58 of these: a member that was over ahead of such a
call counted as good behind it.

No kind reaches the fault that `sent_on` in [KnownWays](../../src/compiler/native/knownways.puck) is an example of: a
loop would end at the moves that its last jump takes along. Going by that example, the shape is a loop that goes on
while a value holds and gives it that value in every turn, so that the way back passes the question at its head. A side
in the middle of the turn then gives a number, and the end of the turn asks for just that number. In 2,800 drawn
programs and 11 written ones the compiler never came there.

`choices` was made for two faults that people found: a way that was not taken read an element or
divided all the same, and a choice took the operand of its other way. The interpreter gave the same wrong
value as the machine code, since the steps were wrong already, so only a model could see it. Of
6,000 programs on that compiler about 440 stopped and 60 to 80 gave a wrong value.

`steps` found that a choice with an `else` around it rounded each of its ways before the rest was worked
out: `(if k == 0 then a / 2 else b / c) * 4 else 1` gave 8 steps for 3, not 6.

In 750 programs `steps` finds 10 with a wrong value on a compiler in which a quotient or a root of `unit64`
stops at 2 inside of a formula and nobody says so, and 19 that are refused on one in which the product in
`a * sqrt(w * 9)` does not hear that its place expects a `fixed64`.
In as many it finds 3 on one that takes a formula of `unit64` past the end of the type for a name
without a type, one of them a lane. On one that rounds a lane where it is taken of a formula, and does
not let the place say its type through it, it finds 6 with a wrong value and 3 that are refused.

`steps` finds seven of ten mistakes in the rounding, in 6,000 programs:

| Mutation | Found |
|---|---|
| A sum of 128 bits forgets whether it is odd | 82 |
| A half between two steps goes the wrong way: in a pair of words | 48 |
| in a division | 30 |
| in a product with a fraction | 20 |
| in one word | 4 |
| `floor` of a number below 0 | 22 |
| The bits below a word are lost | Seldom: 2 |
| The end that a sum stopped at, a quarter of a step in a root, `a > b * 2^s` one step off | No |

In [jumps](../../src/compiler/jumps.puck) `checked` finds a carry that is asked the wrong way round where the
sum that fits jumps on, 28 times in 3,000 programs.

Two others are no trial, since the whole compiler comes out in the same bytes with
them: the question in `is_late` whether a use stands under a loop, and the names of the parts of a
closed function.
