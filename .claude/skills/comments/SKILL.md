---
name: comments
description: How comments and public documentation (`///` and `//`) are written and kept true in Puck sources. Use it whenever you write or change Puck code, since a change to code is a change to what its comments say: before you save a new or mended function, when you move or delete code that a comment speaks of, when you put a number into a comment, and when asked to document, review or clean up comments, from one function to a whole folder.
---

# Comments

A change to code is not done until every comment that speaks of that code is true of it and reads as part of its
file. [spec/words.md](../../../spec/words.md#comments) is the contract. This page is how to meet it while you work.

## Read beside before you write

Before your first comment in a file, read the file's own, and one of these that is near in kind to what you write.
Your sentence should be able to stand among them without a reader noticing a second author.

| What you write | Read first |
|---|---|
| The header of a module | `Uuids`, at the top of [uuids.puck](../../../src/std/maths/uuids.puck) |
| A public function with inputs it refuses | `Samples.chance` in [samples.puck](../../../src/std/maths/samples.puck), `BigIntegers.read_decimal` in [bigintegers.puck](../../../src/std/maths/bigintegers.puck) |
| A note for whoever changes the code | Around `align_down` in [integers.puck](../../../src/std/maths/integers.puck) |
| A comment in a test | The `example` of `Samples.interval` in [samples.puck](../../../src/std/maths/samples.puck) |

## Who reads it

`///` is for the caller: an intelligent high school student who understands basic programming. Say what the thing
computes, when to choose it, how to use it correctly and what comes back. Answer what a caller of this subject asks
and cannot see in the signature, at the declaration where they would ask it: the unit, the rounding, the ends of a
type, how it fails. Say what holds, exactly, and where it stops holding: the bound of an error, the input from which
a result saturates. Use the established name of a thing, and a worked value where an adjective would stand.

It is a reference and not a lesson: it states what is so, once, at the declaration where it is asked, and leaves
out how one comes to see it. Say it in the words of the code and of its subject. A picture of the thing in other
terms is one more thing for the reader to work out, and it tells them no fact. "Parses [text] as 1 to 5,120 ASCII
decimal digits into [out]" needs none. What several declarations share stands once, in the header of the module or
at the first of them.

The first sentence is all that the index shows, so it says by itself what the thing is or does:
`bootstrap/seed/puckc ask <Module>` shows each as the index does. One that leans on a neighbour, "Like [push] but at
the front", tells the index nothing. Where several declarations differ in one respect, each still opens with what it
is, and then says only what sets it apart. A name in square brackets is a link that the checker and `puckc rename`
follow. A name in backticks is followed by neither.

`//` is for whoever has to change this code next. It earns its place by what the code cannot show: a decision, a
constraint, an invariant, why a bound, width or order is what it is, why the simpler formula would be wrong. A
number that somebody picked says that it is a choice. A comment that retells the line under it goes.

The comments inside `example`, `property` and `identity` blocks are comments like any other.

## When you change code

1. **Find what speaks of it.** The comment above it, those inside it, its `///`, the header of its module, the
   comments in its tests, and what its callers say of it. `bootstrap/seed/puckc ask <Module>.<name>` lists callers and
   links.
2. **Make each true of the code as it is now.** Say nothing of how it was: no "no longer", no "used to", no "now".
   The history keeps that. The reason for the form the code has is another matter, and it often names the form that
   would be wrong: "the larger number is subtracted from, since the other order would go below zero" is a reason,
   whether or not the code ever had the other order.
3. **Lose nothing that was known.** Before you rewrite or delete a comment, name to yourself each thing it tells. Every
   one that is still true is still told afterwards, there or in a better place. "X, because Y" must not come out as
   "X", and "every caller does Z" must not come out as "for example Z". Reasons go first, and nobody notices.
4. **Work out what you state.** Do the arithmetic for every number and bound that you write. For a length, count or
   limit, take a longest and a shortest input through the loops and their `bound`s. Before you say what room a value
   needs, say what bounds it: a width that the types allow is not a width that the values reach. How the language
   rounds, saturates and fails is in [spec/arithmetic.md](../../../spec/arithmetic.md) and
   [spec/lang.md](../../../spec/lang.md): look it up, and do not suppose it. What a comment says the compiler makes
   of the code, `bootstrap/seed/puckc ask <Module>.<name> --code` shows. Tell a guarantee from a detail of the
   implementation, and what was measured from what was assumed.
5. **Where a comment and the code disagree and it is not your change**, find out which is wrong with a small program.
   If it is the code, that is a fault with a commit and a case of its own. Do not word the comment around it.

Working a comment through the code beside it is how three wrong results were found in `src/std/maths` that no test
had shown: a comment promised a length that the loop behind it could not reach.

## Before you call it done

Read the comments of your change once more with the lines above and below them, as somebody who opens the file for
the first time to use or change it, and then beside the passage that you read first: would each of your sentences
stand in it? Mend where you stumble: a sentence that says nothing, two that say the same, a
hedge that commits to nothing, a `///` that reports what the tests check where it should say what the function
guarantees, or several declarations that open with one frame though they differ in what their reader has to know.

Then `bootstrap/seed/puckc check <file>`, `check --links` and `format --check <file>`.

## A whole folder

To bring every comment of a folder to this standard at once, you lead a relay of readers:
[references/folder.md](references/folder.md).

## Measuring this skill

[evals](evals) holds changes of code from the history of this repository, each with what a good set of comments
beside it has and lacks. Run them after a change to this page, and add a case when a comment that went wrong shows
something this page does not prevent.
