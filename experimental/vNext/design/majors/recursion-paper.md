# Paper: a function that calls itself

**This page ends** when its part is built.

## The proposal

A recursive function states its limits in its header, and it stays a real call on the processor.

- `depth N`: at most N calls are open at once, the first included. This settles the stack.
- `bound N`: at most N calls in all, counted from one call from outside. This settles the time.

Past a limit, a recursive call takes its `else`. Without one it is a fault, as in `while c bound N`.
If `depth` is a formula over the parameters, the compiler proves that each recursive call makes it smaller. Then nothing is counted and nothing can fail.

## Four programs

Without the new words and the `else` after `nested`, all four pass the checker in my trial copy.

A tree:

```puck
fn total(of: [Node], at: u32) -> u64 depth 64 bound 4096 {
  if at == 0 { return 0 }
  let n = of[at] else { return 0 }
  return wrap(total(of = of, at = n.left) + n.value + total(of = of, at = n.right))
}
```

An opponent that looks four moves ahead:

```puck
fn best(own: u32, other: u32, left: u32 in 0..=4) -> i32 in -1000..=1000 depth left + 1 {
  if won(b = other) { return -100 - i32(left) }
  if left == 0 { return 0 }
  var top: i32 in -1000..=1000 = -1000
  for i in 0..9 {
    let move = 1u32 << i
    if (own | other) & move != 0 { continue }
    top = max(top, -best(own = other, other = own | move, left = left - 1))
  }
  return if top == -1000 then 0 else top
}
```

Nested parts, where the caller learns of a limit:

```puck
fn right(parts: [Part], at: u32) -> fixed64? depth 32 bound 1024 {
  let part = parts[at] else { return none }
  var far = part.offset + part.half
  var next = part.inside
  while next != 0 bound 1024 {
    let inner = right(parts = parts, at = next) else { return none }
    far = max(far, part.offset + inner)
    next = parts[next].beside else { return none }
  }
  return far
}
```

Functions that call each other, for `2 * (3 + -4)`:

```puck
fn value(t: &Text) -> i64 { return sum(t = &t, least = 1) }

fn sum(t: &Text, least: u32 in 1..=3) -> i64 depth 4 - least {
  var all = operand(t = &t)
  while true bound 4096 {
    let sign = next(t = &t)
    let tight: u32 in 0..=2 = if sign == '*' then 2 else if sign == '+' then 1 else 0
    if tight == 0 or tight < least { break }
    t.at = wrap(t.at + 1)
    let more = sum(t = &t, least = tight + 1)
    all = if sign == '*' then wrap(all * more) else wrap(all + more)
  }
  return all
}

fn operand(t: &Text) -> i64 {
  let first = next(t = &t)
  if first != '(' and first != '-' { return number(t = &t) }
  t.at = wrap(t.at + 1)
  let inner = nested(t = &t, sign = first == '-') else {
    t.failed = true
    return 0
  }
  return inner
}

fn nested(t: &Text, sign: bool) -> i64 depth 200 bound 4096 {
  if sign { return wrap(-operand(t = &t)) }
  let inner = value(t = &t)
  t.at = wrap(t.at + 1)
  return inner
}
```

## What they become: calls, not frames

I argue against the loop over frames. I timed both in a copy of the compiler that lets recursion through (Ryzen 7800X3D, shared machine, least of 150 runs, 2,000 for the opponent; three rounds agree within 3%):

| Program | Calls | Calls that count depth and total | Loop over frames, by hand |
|---|---|---|---|
| Tree, 100,000 nodes | 589 µs | 649 µs | 782 µs |
| Arithmetic, 139 KB | 591 µs | 638 µs | 702 µs |
| Opponent, 5 moves | 86 µs | nothing to count | 112 µs |

- The processor predicts where a call returns. A loop must branch on it.
- PIR has no jumps, so a frame that resumes inside nested loops must re-enter each one, as scripts do. That is much more work in the compiler.
- Frames would not help shaders: PIR gives shaders no memory for them.

Calls cost more stack: 40 to 120 bytes each, against 12 to 16 for a frame.

## The six questions

1. **Depth.** Stated, or a proved formula, like SPARK's [`Subprogram_Variant`](https://docs.adacore.com/spark2014-docs/html/ug/en/source/subprogram_contracts.html) and Dafny's `decreases`.
2. **Time.** Two numbers. `bound` may be left out where `depth` and the loops give at most 2³² − 1 calls: `best` makes at most 7,381. The longest price is calls times the dearest body.
   A last call gets no special rule: each call takes a level, so `depth` alone ends every program. The compiler may make a jump of such a call where that saves time, and nothing in the program can tell.
3. **Several functions.** Each cycle needs a function with `depth`. Those with a number share one count and state the same limits. [Zig](https://github.com/ziglang/zig/issues/1006) also breaks cycles at a marked call.
4. **References, views, `&State`, `T`** work as in any call. A block can be handed on, but not made anew at each level. A script cannot wait inside; that needs frames in state, later.
5. **Machine.** Real calls. Stack is the depth times the frames on the longest path, within today's 768 KiB for a world. Shaders refuse recursion at first; small depths could become copies. [Metal](https://developer.apple.com/documentation/metal/mtltilerenderpipelinedescriptor/maxcallstackdepth) has the author state a depth.
6. **Fault:** `` nested -> value -> sum -> operand -> nested: more than 200 calls deep (`depth 200`) ``. `why` goes through these calls as through any others.

## Steps

1. Header, rules, messages: `Front/Parser.cs`, `Formatter.cs`, new `Checker.Recursion.cs`, `spec/lang.md`; the same syntax in `src/compiler`.
2. `depth N` on a PIR function: `Verifier.cs`, `Interpreter.cs`, `Bodies.cs`, `Versions.cs`, `Lowering.cs`, `Inliner.cs`. The interpreter must use less C# stack first: 50 levels overflow 1 MB today.
3. Stack and price: `X64/Linker.cs`, `Cost.cs`. Then `Why.Slice.cs`.
4. The trial: expressions of `grammar.puck`, and the opponent.

## Three faults to plant

1. The proof accepts "not greater" for "smaller": `front/refused` must fail.
2. The limit is off by one: `compiler/same` must fail, with texts of 165 to 201 nested brackets added.
3. The stack leaves out one function of a cycle: a run at full depth must use more than was promised.

**Found on the way:** today's `grammar.puck` gives up at 170 nested brackets, where `Parser.cs` takes 198. Each uses 6 of its 1,024 frames.
