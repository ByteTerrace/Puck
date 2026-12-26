---
name: puck-vnext
description: >-
  Use for Puck vNext development, including the compiler,
  standard library, runtime, worlds and language reference.
---

# Writing Puck vNext code

Start at the root of the checkout with [puckc setup](../../../spec/author.md#set-up).
[Puck in one page](../../../spec/syntax.md) shows the syntax and where it differs from other languages.
For a port, see [habits that change the result](references/habits.md).
The [library guide](../../../src/std/README.md) explains which module to use.
`puckc ask Name` lists module exports from syntax alone. `puckc ask Name.function` shows a declaration and its uses.
`puckc reference src/std` indexes the library by module and type.
To change a name, a parameter list or the module of a declaration, use `puckc rename`, `puckc change` and `puckc move`:
they follow the declaration into every program that uses it, and leave alone what only has the same name.

## Tests

Run `puckc check` on what you changed. After a compiler change, run `puckc seed`,
which puts the new compiler into the [seed](../../../bootstrap/seed/README.md)
once it has made itself again. After a change to what a [save keeps](../../../src/puckc/README.md#what-a-save-does-again),
run `puckc edits`.

Before a merge, `puckc check --web` tries the blocks as WebAssembly too, which a plain
`check` leaves out. After a change of the checker `puckc check --why` checks
the sources as `puckc why` plays them too, which nothing else does.
`puckc explain --check` runs each program that `puckc explain` shows, and names a code
that has none.
`puckc states` compares each world's final state with
[states.txt](../../../spec/states.txt), plays the
[replays beside the worlds](../../../spec/input.md#a-test-of-a-world) and saves into running worlds,
a mistake among the saves. For an intended change,
use `puckc states --keep` and explain why in the commit. Trace unexpected changes
with [puckc why](../../../src/puckc/README.md#asking-why).

After a change to a module that threads share without a lock, link and run
[threadtrials](../../../tests/threadtrials/threadtrials.puck), whose head has the commands.

Run no suite unless the owner asks. This includes records, the price board,
planted mistakes, timings and a second platform, even at merge or in the background.
Say what you did not check.

## When the checker refuses code

`puckc explain T011` lists cases. `puckc explain T011.stack` shows a correction.
See [diagnostics](../../../spec/lang.md#diagnostics) for automatic edits.

A refusal can mean a missing proof. Check the [range](../../../spec/lang.md#how-the-checker-infers-ranges)
at the failing operation. Changing the domain, clamping a result or replacing a zero
divisor with one changes the contract. For a real miss, the caller can handle
[failure](../../../spec/lang.md#failure).

## A worked module

A round trip can hide a mistake shared by both functions. Write it as an
[`identity`](../../../spec/lang.md#what-is-the-same) with a second way
behind `via`. With `=>` the compiler takes the right side for the left one in every
caller, but only where it can [prove the line or try every
input](../../../spec/lang.md#what-the-arrow-changes), and refuses it otherwise.
Here the first
[property](../../../spec/lang.md#documentation) uses the
remainder to specify rounding independently of the implementation. The second
also describes when alignment must fail.

```puck
/// Small integer and box helpers.
module Sample

/// Axis-aligned box over two or three lanes.
export struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3

/// Returns `a / b` rounded up toward positive infinity.
export fn ceil_divide(a: T in 0.., b: T in 1..) -> T in 0..=a where T in integer {
  if a == 0 { return 0 }
  let before = (a - 1) / b
  return before + 1
}

property(a: T in 0.., b: T in 1..) {
  ceil_divide(a = a, b = b) == wrap(a / b + (if a % b == 0 then 0 else 1))
}

example { ceil_divide(a = 7u32, b = 3) == 3 }

workload(a: u64 in 0..1048576) { ceil_divide(a = a, b = 64) }

/// Returns `x` aligned up to a multiple of `to`, or `none` on overflow.
export fn align_up(x: T, to: T in 1..) -> T? where T in unsigned {
  let past = x % to
  if past == 0 { return x }
  let more = wrap(to - past)
  if x > wrap(~T(0) - more) { return none }
  return wrap(x + more)
}

property(x: T, to: T in 1..) {
  let down = x - x % to
  let up = align_up(x = x, to = to) else { return down != x and wrap(~T(0) - down) < to }
  up % to == 0 and up >= x and wrap(up - x) < to
}

/// Clamps `point` to `of` across two or three lanes.
export fn nearest(of: Box(N), point: fixed64xN) -> fixed64xN where N in 2..=3 {
  return max(of.least, min(point, of.greatest))
}
```

## Machine code

[Reading a listing](references/loop.md) covers target differences and limits of the estimates.
A [workload](../../../spec/lang.md#what-a-function-usually-gets)
stands for real callers. Changing its inputs changes the question.
