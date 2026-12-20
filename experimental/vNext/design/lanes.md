# One function for any number of lanes

The owner's go: 12-20, 09:32. Not built. This page goes when it is.

`mix` and `mix3` are the same line, and so are 14 more pairs and triples in std. `Vectors` has 32 functions for 8 names.

## What you write

```puck
export fn mix(a: TxN, b: TxN, t: T) -> TxN where T in fraction, N in 1..=4 {
  let f = clamp(t, 0, 1)
  return a * (1 - f) + b * f
}

export fn within(a: TxN, b: TxN, r: T) -> bool where T in fraction, N in 2..=4 {
  if any(abs(b - a) > r) { return false }
  let d = b - a
  return sum(d * d) <= r * r
}
```

- **`TxN`** has `N` lanes of `T`. `fixed64xN` and `unit(T)xN` go too. One lane is the number itself, so `mix` also takes two plain numbers.
- **`N`** is a whole number in the body, as a `const` without a type is.
- A call names nothing: `mix(a = here, b = there, t = 0.5)`. The first argument with a type says `T` and `N`; a bare `(1, 2, 3)` has three lanes.
- Where the arguments differ in their lanes, the message names both: "`a` has 3 lanes, and `b` has 2".

## Three words for lanes

Without them a body over `N` lanes cannot add them up or ask about them. They serve plain vectors too.

| | |
|---|---|
| `sum(v)` | the lanes added. Inside a formula it is part of it: `sum(a * b)` rounds once, as `a.x * b.x + a.y * b.y` does |
| `all(c)`, `any(c)` | whether a comparison holds in every lane, or in one: `all(low <= p)`, `any(v != 0)` |

A comparison of vectors stands only inside `all` and `any`. Alone it stays refused, since `a <= b` does not say which of the two is meant.
What `all` has found is known of each lane, as it is today of a comparison that names them.

## What stays apart

`cross` and `cross3`, `Noise.value` and `value3`, `Zorder.cell` and `cell3` are different formulas. `unit` needs one form for fixed-point numbers and one
for floats. Nothing indexes a lane by a counter: no function in std asks for it.

## What becomes of std

| | Functions now | Then |
|---|---|---|
| `Vectors` | 32 | 9: `dot`, `cross`, `cross3`, `magnitude`, `distance`, `within`, `mix`, and `unit` twice |
| `Boxes` | 18 | 9, with the struct below |
| `Springs` | 3 | 1, with the struct below |

The numbered names go. The machine code of each version must be what the hand-written one has today; the price board shows it.

## A struct with lanes

`Boxes` and `Springs` hold their vectors in a struct: `Box(2)` and `Box(3)`, `Spring(1)` to `Spring(3)`. A struct may have a number of lanes, and
nothing else open (the owner, 12-20, 09:36).

```puck
export struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3

state { room: Box(3) }
export fn grown(of: Box(N), by: fixed64xN) -> Box(N) where N in 2..=3 {
  return Box(least = of.least - by, greatest = of.greatest + by)
}
```

Each number of lanes is a struct of its own, named `Box(3)` in interfaces, so saves and edits work as with any other: from `Box(2)` to `Box(3)` a
field changes its type. A layout holds the members, not the name, so `Box` becoming `Box(2)` moved no layout. Written as a value, `Box(least = ...)`
takes its lanes from its members or from the type expected. A struct for any type `T` stays out.

`Boxes.crossed` stays two functions, `crossed` for `Box(2)` and `crossed3` for `Box(3)`: it narrows the span axis by axis, and nothing reads a lane
by a counter.

## How it is built

1. Built: `sum`, `all` and `any` for plain vectors, in ticks and shaders. `Boxes` and `Vectors` use them.
2. Built: `TxN` in functions. `Vectors` has 9 functions.
3. Built: structs with lanes. `Boxes` has 10 functions and `Springs` one `follow`. `Chance` has one `hash2` and one `hash3` for one lane and four.

The law on formulas draws `sum` beside the lanes written out, and `TxN` beside each number of lanes. Planted once: `sum` that rounds each product.
