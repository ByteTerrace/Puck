# Splitting the verdict on a source in two

A design, 2026-12-31. The split is not built. It changes what a check trusts, so the owner decides. The first step of the
advice at the end is built, and its numbers stand there.

## Why

`check --program puckc` with one body of `src/std/text/texts.puck` edited, Steam Machine, all threads, 79ee7db8e6:

| | |
|---|---|
| sources that are checked again | 621 of 843 |
| sources that are read for that | 740, of which 23 twice |
| time | 28.0 to 28.4 s |
| of that, reading | 14.2 s: 38.6 s of all threads, of which 25.2 s are memory summaries, 5.2 s of them of `Bodies` alone |
| of that, checking the functions for memory | 4.7 s: 17,939 functions, 13.8 s of all threads |
| blocks that ran | 810 in 198 files; 758 were known by the code that they reach |

The stamp of a source has the code of all that it leads to, with the bodies ([Verdicts](../../src/compiler/whole/verdicts.puck), `put_all`).
So 621 sources fall, although the edit changes nothing that they can see. What they would find is the same, and it is worked out again.

## What a verdict is split into

**What was found by reading**: the mistakes and remarks, how many blocks there are of each sort, what memory check and proofs say, and which
functions they gave up on. It hangs on the source itself and on what the others *say of themselves*.

**What the tests did**: that each block held, in which ways it ran, and which ones did not run whole. It hangs on the code that they *reach*.

A source is right only if both are there. A mistake in either is never kept, as now.

## The two keys

**The face of a source** is new: the digest of all that another one can learn of it. It has its tokens without comments, tests and the bodies
of its functions; what the summaries say of each function (what it keeps, gives back, changes, compares and ranks); and the bodies all the
same where somebody else needs them: a generic function, one that a constant ran, one that is a formula. `Recalling.stamp` makes nearly
this for a build today.

- **First key**: the whole text of the source, the faces of all that it leads to, the files that its constants name, what others learned of its
  types, and what all stamps have in common (compiler, processor, effort).
- **Second key**: for each block the digest of the steps of every function that it reaches, in whatever source, with the inputs, the limits and
  the ways. The book of blocks has this today, but asks it only once the steps are made, so all is read for it. To ask it without
  reading, each source keeps by function the digest of its steps and the names of those that it calls.

A face is known only when its source was read. So `decide` can no longer say everything at the beginning: it goes from the sources that
lead nowhere upward. A source that changed is read; if its face is what it was, nobody above it falls by the first key.

## What falls

| Edit | Now | By the two keys |
|---|---|---|
| a comment | 1 source | 1 source |
| a body, and the summaries stay | all that lead there (621) | first: that source. Second: the blocks that reach the function (at most the 810 in 198 files) |
| a body, and a summary changes | the same 621 | first: as far up as the summaries change. Second: as above |
| a signature | 639 | nearly the same: the face is another one |
| an import | 8, and 673 are read | first: 1, if what its face says stays. Reading them is not saved by the key alone |

## What it can save, and what it cannot

For the body above, as an estimate and no measurement: the check of functions falls away nearly whole (4.7 s). The 198 files with blocks still
have to be read with what they lead to, to make the steps, and that is probably most of the 740. What is saved there is the summaries, if they
are kept with the face: 25.2 of 38.6 s of thread time. **The 28 s would become 15 to 20 s, not one.** To get below that, the steps of a function
would have to be kept too, so that a source that did not change is not read at all. That is a third store and not part of this page.

**A signature gains hardly anything.**

## What it costs to keep

The store of verdicts has 796 kB for this program now, that of the blocks 313 kB. A face is 32 bytes for each source. The digests by function
would be 32 bytes and the numbers of the calls for each of about 24,000 functions: 1 to 2 MB, by reckoning. The summaries were not reckoned.

## What is trusted then that is not trusted now

1. **That a face leaves nothing out.** If a check can see something of another source that the face does not have, a wrong program is told as
   right. Now the whole code stands in the stamp, so nothing can be forgotten. This is the price of the split.
2. **That the steps decide the machine code.** Now a block runs again if the bytes of its code are others. The passes take several functions
   together, so code can change where no step that the block reaches did. The second key would not see that. Either the passes are held to it,
   or the machine code stays with the key by bytes, which means linking each time.
3. **That a mistake found once is found by the same path.** The order of messages must not hang on which half was known.

## The cases that would show a wrong split

Each with a cache against without one, byte for byte, and each with a mutant that leaves that part out of the face:

- a body that begins to keep a view of its argument, and a caller two sources further that ends the memory first (must be told);
- a body that begins to give back what it was handed;
- a function that a constant of another source runs, with another body: the constant changes;
- a generic function whose body no longer fits a type that another source gives it;
- a function whose cost, ranks or compared secrets change, for a caller that takes secrets;
- a source that learns something of the types of another one that does not name it;
- a new declaration with a name that another source finds somewhere else today;
- a test that reaches the changed function only through a third source, and one that reaches it through a value that is a function;
- an edit there and back again;
- `edittrials`, whose drawn edits rarely change a summary: it needs one that does.

A check with `--cache-verify` has to hold both halves against what is found anew, and a face against the look that was really taken, as
`Verdicts.keep` does with the sources today. A check that finds more than the face has keeps nothing and says so.

## What I would do

First keep in `check` what the checks of functions found, by the keys that a build has for them. That aims at the same 4.7 s, without
the first new trust of a whole verdict in the face. Then keep the summaries by the face, which aims at the 25.2 s. Measure. Only if what
is left is worth it, split the verdict, the half that was read first, and the half of the tests only with an answer to the second point
above.

### The first step, measured

`check` keeps one result for each module, in the file of the verdicts, by the keys of all its functions. The store of a build has one for
each function and all proofs; opening that took as long as it saved. Steam Machine, all threads, `check --program puckc`, two runs each:

| Edit of a body in | Whole command before | after | The checks before | after | Functions checked before | after |
|---|---|---|---|---|---|---|
| `src/std/text/texts.puck` | 29.5, 29.7 s | 25.8, 26.2 s | 4.8 s | 1.2 s | 18,404 | 273 |
| `src/std/collections/supplies.puck` | 25.3, 25.2 s | 23.1, 22.9 s | 4.0 s | 1.7 s | 14,100 | 2,606 |
| nothing kept, one run | 65.5 s | 66.9 s | | | | |

Of what the checks still take, 1.1 s is one thread that makes the keys.
