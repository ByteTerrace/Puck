# What the memory check gets wrong

Programs on which the check of memory (`E011`, `E014`, `E019`) was wrong at 17bac2d94a of `vnext-0.0.1`, by the seed that is
there. They come from five older branches, in the language as it is now. This branch is a list to work down and not
for landing: a program that comes out right belongs into [cases](../cases/README.md), and its row goes away here.

    puckc check gaps/missed/E019-wrong-mark.puck

A line with `says E019` has to be refused with that code. `check` says `missing expected diagnostic` where it is not, and
`The diagnostics match the case` once all of a program is right.

## Accepted, and wrong: the mistake is named in the program

| Program | Today | From |
|---|---|---|
| [E011-a-buffer-of-a-block](missed/E011-a-buffer-of-a-block.puck) | 2 of 2 told mistakes are missed, and 1 that no line names told | `memory-judged` |
| [E014-generic-writer](missed/E014-generic-writer.puck) | 1 of 1 told mistakes are missed | `memory-judged` |
| [E019-a-block-from-the-next-source](missed/E019-a-block-from-the-next-source.puck) | 1 of 1 told mistakes are missed | `memory-took` |
| [E019-a-container-that-grows-behind-a-call](missed/E019-a-container-that-grows-behind-a-call.puck) | 5 of 12 told mistakes are missed, and 2 that no line names told | `memory-took` |
| [E019-a-supply-that-lies-beside-its-arena](missed/E019-a-supply-that-lies-beside-its-arena.puck) | 2 of 2 told mistakes are missed | `twins-made-of` |
| [E019-a-view-released-by-its-second-name](missed/E019-a-view-released-by-its-second-name.puck) | 2 of 2 told mistakes are missed | `twins-made-of` |
| [E019-an-arena-over-a-block-of-the-one-reset](missed/E019-an-arena-over-a-block-of-the-one-reset.puck) | 2 of 2 told mistakes are missed | `twins-made-of` |
| [E019-an-arena-reset-beside-its-source](missed/E019-an-arena-reset-beside-its-source.puck) | 2 of 2 told mistakes are missed | `twins-made-of` |
| [E019-an-arena-reset-by-its-second-name](missed/E019-an-arena-reset-by-its-second-name.puck) | 2 of 2 told mistakes are missed | `twins-made-of` |
| [E019-an-arena-reset-under-its-supply](missed/E019-an-arena-reset-under-its-supply.puck) | 2 of 2 told mistakes are missed | `twins-made-of` |
| [E019-an-index-that-may-grow-on-many-ways](missed/E019-an-index-that-may-grow-on-many-ways.puck) | 1 of 1 told mistakes are missed | `memory-took` |
| [E019-by-value-local-sources](missed/E019-by-value-local-sources.puck) | 1 of 1 told mistakes are missed | `memory-judged` |
| [E019-deep-paths](missed/E019-deep-paths.puck) | 2 of 3 told mistakes are missed | `memory-judged` |
| [E019-grown-over-many-steps](missed/E019-grown-over-many-steps.puck) | 2 of 10 told mistakes are missed | `memory-judged` |
| [E019-kin-across-members](missed/E019-kin-across-members.puck) | 2 of 2 told mistakes are missed | `memory-judged` |
| [E019-loaded-between-two-ends](missed/E019-loaded-between-two-ends.puck) | 1 of 4 told mistakes are missed | `memory-judged` |
| [E019-one-place-twice-in-a-round](missed/E019-one-place-twice-in-a-round.puck) | 1 of 3 told mistakes are missed | `memory-judged` |
| [E019-one-source-under-two-names](missed/E019-one-source-under-two-names.puck) | 8 of 8 told mistakes are missed | `memory-took` |
| [E019-quiet-block-calls-block](missed/E019-quiet-block-calls-block.puck) | 2 of 2 told mistakes are missed | `memory-judged` |
| [E019-shown-before-the-call-no-more](missed/E019-shown-before-the-call-no-more.puck) | 7 of 7 told mistakes are missed | `memory-judged` |
| [E019-slice-of-arrays](missed/E019-slice-of-arrays.puck) | 2 of 2 told mistakes are missed, and 1 that no line names told | `memory-judged` |
| [E019-still-names-and-rows](missed/E019-still-names-and-rows.puck) | 1 of 3 told mistakes are missed, and 3 that no line names told | `memory-judged` |
| [E019-transitive-facts](missed/E019-transitive-facts.puck) | 1 of 2 told mistakes are missed | `memory-judged` |
| [E019-twins-maybe-alias](missed/E019-twins-maybe-alias.puck) | 1 of 1 told mistakes are missed | `memory-judged` |
| [E019-wrong-mark](missed/E019-wrong-mark.puck) | 2 of 2 told mistakes are missed | `memory-judged` |
| [E022-limits](missed/E022-limits.puck) | 3 of 3 told mistakes are missed | `memory-judged` |
| [near-memory-by-other-names](missed/near-memory-by-other-names.puck) | 6 of 106 told mistakes are missed, and 11 that no line names told | `memory-judged` |
| [near-memory-two-places-show-one-block](missed/near-memory-two-places-show-one-block.puck) | 16 of 21 told mistakes are missed | `memory-judged` |

## Accepted, and wrong: the damage is shown

Nothing in these is refused. Each tells in its first line which promise it breaks, and its example holds only if that
happened, such as a number in `0..=3` that is more than 3. What should be refused, and where, is not decided yet.
Some of these might be for `unsafe` to answer.

| Program | Today | From |
|---|---|---|
| [a1-kept-buffer](open/a1-kept-buffer.puck) | its example shows the damage | `vnext-doors` |
| [a2-kept-buffer-view](open/a2-kept-buffer-view.puck) | its example shows the damage | `vnext-doors` |
| [a3-two-over-one](open/a3-two-over-one.puck) | its example shows the damage | `vnext-doors` |
| [a4-parts-that-overlap](open/a4-parts-that-overlap.puck) | its example shows the damage | `vnext-doors` |
| [a5-buffer-over](open/a5-buffer-over.puck) | its example shows the damage | `vnext-doors` |
| [a6-arena-in-arena](open/a6-arena-in-arena.puck) | its example shows the damage | `vnext-doors` |
| [a7-list-over](open/a7-list-over.puck) | its example shows the damage | `vnext-doors` |
| [a8-handed](open/a8-handed.puck) | its example shows the damage | `vnext-doors` |
| [b1-copy-put-back](open/b1-copy-put-back.puck) | its example shows the damage | `vnext-doors` |
| [c1-used](open/c1-used.puck) | its example shows the damage | `vnext-doors` |
| [c2-most](open/c2-most.puck) | its example shows the damage | `vnext-doors` |
| [c3-ready](open/c3-ready.puck) | its example shows the damage | `vnext-doors` |
| [c6-large-of-reserve](open/c6-large-of-reserve.puck) | its example shows the damage | `vnext-doors` |
| [e1-two-names](open/e1-two-names.puck) | its example shows the damage | `vnext-doors` |
| [e15-supply-too-long](open/e15-supply-too-long.puck) | the interpreter stops at memory that is not there | `vnext-doors` |
| [e17-buffer-too-long](open/e17-buffer-too-long.puck) | the interpreter stops at memory that is not there | `vnext-doors` |
| [e25-two-of-a-desk](open/e25-two-of-a-desk.puck) | its example shows the damage | `vnext-doors` |
| [i5-arena-of-a-block](open/i5-arena-of-a-block.puck) | the interpreter stops at memory that is not there | `vnext-doors` |
| [i8-buffer-made-again](open/i8-buffer-made-again.puck) | the interpreter shows the damage, and native code does not | `vnext-doors` |
| [i9-room-in-a-buffer-again](open/i9-room-in-a-buffer-again.puck) | the interpreter shows the damage, and native code does not | `vnext-doors` |
| [m1-supply-and-arena](open/m1-supply-and-arena.puck) | its example shows the damage | `vnext-doors` |
| [m2-source-and-arena](open/m2-source-and-arena.puck) | its example shows the damage | `vnext-doors` |
| [m4-outer-and-inner](open/m4-outer-and-inner.puck) | its example shows the damage | `vnext-doors` |
| [n3-credential](open/n3-credential.puck) | its example shows the damage | `vnext-doors` |
| [n4-box](open/n4-box.puck) | its example shows the damage | `vnext-doors` |
| [p3-secret](open/p3-secret.puck) | its example shows the damage | `vnext-doors` |

## Refused, though right as the branch has it

| Program | Today | From |
|---|---|---|
| [a-container-that-grows-behind-a-call](refused/a-container-that-grows-behind-a-call.puck) | refused with E019 | `memory-took` |
| [a-grow-that-fails-goes-away-ahead-of-the-next-one](refused/a-grow-that-fails-goes-away-ahead-of-the-next-one.puck) | refused with E019 | `memory-took` |
| [a-helper-that-only-says-no](refused/a-helper-that-only-says-no.puck) | refused with E019 | `memory-took` |
| [elements-of-two-blocks-behind-two-calls](refused/elements-of-two-blocks-behind-two-calls.puck) | refused with E019 | `memory-took` |
| [elements-renewed-turn-by-turn](refused/elements-renewed-turn-by-turn.puck) | refused with E019 | `memory-took` |
| [memory-dead-and-unread](refused/memory-dead-and-unread.puck) | refused with E019 | `memory-judged` |
| [memory-emptied-or-lent](refused/memory-emptied-or-lent.puck) | refused with E019 | `memory-judged` |
| [memory-given-back-then-emptied](refused/memory-given-back-then-emptied.puck) | refused with E019 | `memory-judged` |
| [memory-made-ready-in-a-loop](refused/memory-made-ready-in-a-loop.puck) | refused with E019 | `memory-judged` |
| [memory-ran-for-sure](refused/memory-ran-for-sure.puck) | refused with E019 | `memory-judged` |
| [memory-runs-that-never-lend](refused/memory-runs-that-never-lend.puck) | refused with E011 | `memory-judged` |
| [memory-runs-that-write-over](refused/memory-runs-that-write-over.puck) | refused with E019 | `memory-judged` |
| [memory-two-places-show-one-block](refused/memory-two-places-show-one-block.puck) | refused with E019 | `memory-judged` |
| [memory-written-between-two-runs](refused/memory-written-between-two-runs.puck) | refused with E019 | `memory-judged` |
| [one-place-under-two-names](refused/one-place-under-two-names.puck) | refused with E019 | `memory-took` |
| [set-anew-in-a-loop-right](refused/set-anew-in-a-loop-right.puck) | refused with E019 | `told-loops` |
| [site-names-keep-sources-apart](refused/site-names-keep-sources-apart.puck) | refused with E019 | `memory-judged` |

[two-supplies-of-one-struct.patch](refused/two-supplies-of-one-struct.patch) is a change of the compiler and no program: with it
`puckc check --program puckc` refuses seven callers in other modules with `E011`, though no buffer of theirs is kept. It is
from `deck-e011-shape`, and what that makes does not work as a compiler.

## Refused in another place

All named mistakes are told, and some lines besides. Whether those are wrong too was not looked at.

| Program | Today | From |
|---|---|---|
| [E019-a-view-of-a-list-kept-to-the-next-turn](missed/E019-a-view-of-a-list-kept-to-the-next-turn.puck) | 4 that no line names told | `memory-took` |
| [E019-elements-of-one-block-behind-two-calls](missed/E019-elements-of-one-block-behind-two-calls.puck) | 1 that no line names told | `memory-took` |
| [E019-elements-renewed-turn-by-turn](missed/E019-elements-renewed-turn-by-turn.puck) | 1 that no line names told | `memory-took` |
| [E019-ended-again-for-a-caller](missed/E019-ended-again-for-a-caller.puck) | 2 that no line names told | `memory-judged` |
| [E019-gives-one-answer](missed/E019-gives-one-answer.puck) | 1 that no line names told | `memory-judged` |
| [E019-inlaid-and-forking](missed/E019-inlaid-and-forking.puck) | 1 that no line names told | `memory-judged` |
| [E019-raw-kept](missed/E019-raw-kept.puck) | 1 that no line names told | `memory-judged` |
| [E019-read-behind-which-end](missed/E019-read-behind-which-end.puck) | 3 that no line names told | `memory-judged` |
| [near-memory-ran-for-sure](missed/near-memory-ran-for-sure.puck) | 3 that no line names told | `memory-judged` |
| [near-memory-stored-from-the-block](missed/near-memory-stored-from-the-block.puck) | 4 that no line names told | `memory-judged` |

## Programs that are drawn

On this branch the kind `rooms` of [the generator](../tools/fuzz/README.md) is the one of `case-cover`. It draws a place, how a
view got there, who ends the memory and in which ways, and a model of its own says which line has to be refused:

    bootstrap/seed/puckc link tools/fuzz --platform windows --out-file out/fuzz/fuzz.exe
    out/fuzz/fuzz.exe rooms --seed 1 --count 500 --puckc bootstrap/seed/puckc.exe

Of those 500 the seed of 17bac2d94a gets 109 wrong by that model: 54 have a mistake that it misses, and 55 are refused though the
model calls them right. The model goes by the rules of `memory-judged`. So it also counts a function that frees one member and
reads another one, where only some other function makes the two the same memory. Whether that is to be refused in that
function, in its caller or nowhere is not decided, and the same holds for `E019-kin-across-members` above.

## The branches that these come from

Origin has them no more. Their checks were older tries, far behind the compiler of today. These were their last commits:

| Branch | Commit |
|---|---|
| `memory-judged` | `d622036029f6172aac36c222eec5c2fd51ffbd87` |
| `memory-took` | `cda07c69a0c2a70a200557ecb35787214e2d7462` |
| `told-loops` | `8b3f3d12f82c26363c2c9b7adfa90059ddb9a171` |
| `twins-made-of` | `f9a005b9afca629c6ea942431b690ff960881b4e` |
| `vnext-doors` | `23d2ba21e303d57f46632ddd19d1f93287233789` |
| `deck-e011-shape` | `6a96ba26624d2083e331b168e490fed735bf2180` |
| `case-cover` | `57fb5f7cb3` |
