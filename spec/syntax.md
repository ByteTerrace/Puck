# Puck in one page

For someone who knows other languages and is about to write Puck. The
[language reference](lang.md) has every rule. `puckc check <path>` checks,
`puckc ask Module.function` shows a declaration and its uses, and
`puckc explain T011` shows what a message means and how to mend it.

## A module

```puck
/// Tells what a shop holds.
module Shop
import Lists

/// What something is. Food says for how many days it keeps.
export enum Sort { tool food(u32) }

/// One thing on a shelf.
export struct Thing { name: [u8] price: u32 sort: Sort = .tool }

const most: u32 = 64

/// Returns the price of the first thing called [name], or `none`.
export fn price_of(all: [Thing], name: [u8]) -> u32? {
  return first(for it in all where it.name == name { it.price })
}

/// Adds up the prices of what costs at least [least].
export fn worth(all: [Thing], least: u32) -> u64 {
  return sum(for it in all where it.price >= least { u64(it.price) })
}

/// Takes [percent] off each price.
export fn reduce(all: &[Thing], percent: u32 in 0..=100) {
  for i in 0..length(all) { all[i].price = all[i].price * (100 - percent) / 100 }
}

// How long [sort] keeps, in days.
fn keeps(sort: Sort) -> u32 {
  return match sort {
    tool { 10000 }
    food(days) { days }
  }
}

example {
  let list = stack(Lists.List(memory = stack([Thing; most])))
  list.push(Thing(name = "saw", price = 40)) and list.push(Thing(name = "pie", price = 5, sort = .food(2)))
  reduce(all = &list.used(), percent = 50)
  price_of(all = list.used(), name = "saw") == 20
  worth(all = list.used(), least = 3) == 20
  let last = list.last() else { return false }
  keeps(sort = last.sort) == 2 and price_of(all = list.used(), name = "axe") == none
}
```

`Lists.List` names what the module `Lists` exports, also without the `import`. A name that the module gives to
something of its own wins there.

Each line of an `example` that is a truth value must hold. A
`property(a: u32, b: u32) { ... }` is tried with many inputs, and so is
`identity(x: u32) { f(x = f(x = x)) == x when x > 0 }`, of which both sides must be the same.
With `=>` the compiler puts the right side in the place of the left one. It refuses
such a line unless it proves it, or has at most 65536 inputs to try. The line
`g(x = f(x = x)) == x via slow(x)` also says another way to what `f` gives.
What the operators themselves can become, such as `x * a => x << log(a) when power(a)`, stands in
the `rules` of [OperatorRules](../src/std/maths/operatorrules.puck), and in no other module.

## Ids

```puck
module Values

/// Names one value. A table makes and reads them.
export id Value: u32 with Tables
```

An [id](lang.md#ids) is a number that names a row. It can be compared with `==`, hashed and ranked, and only the
declaring module and those behind `with` convert it, with `Value.named(number = n)` and `v.number`. `id` is a word only
in front of an item, and a name everywhere else.

## What differs from what you know

| Not | But |
|---|---|
| `x: int`, `float`, `string`, `char` | `i32`, `u8` to `u256`, `fixed64`, `bool`, `[u8]` for text, `'a'` is a number (97) |
| `let mut x`, `x++`, `x = y = 0` | `var x = 0`, `x += 1`, one assignment a statement |
| `a && b \|\| !c` | `(a and b) or not c` |
| `c ? a : b` | `if c then a else b` |
| `if (a) x = 1;` | `if a { x = 1 }`, always with braces and without semicolons |
| `switch (op) { case 0: case 1: f(); break; default: g(); }` | `match op { 0, 1 { f() } 0x40..=0x7F { h() } else { g() } }`, where one arm runs |
| `null`, `nil`, `Some(x)`, exceptions | `none` in a `T?`, and plain `x` |
| `@discardableResult`, `(void)f()` | `-> bool extra` behind a result that callers may leave, and `let _ = f()` for any other |
| `x!`, `x?.y`, `x ?? 0` | `x else 0`, `let y = x else { return }`, `if let y = x { ... }`, and `if let y = x then y.a else 0` as a value |
| `f(1, 2)` | `f(a = 1, b = 2)`, in the order of the declaration. The one before the dot and a last single one go without |
| `struct S { a: u32, b: u32 }`, `S { a: 1 }` | members without commas, `S(a = 1, b = 2)` |
| struct without equality or hashing | `struct S without == { a: u32 }` |
| an enum with a type parameter | `enum Found { there(T) gone } where T in any`, then `Found.there(7u32)` or `let x: Found(u32) = .gone` ([a type left open](lang.md#a-type-left-open)) |
| `[]T`, `Vec<T>`, `&mut T` | `[T]` to read, `&[T]` to write, `&T` for one thing to change |
| `List<u32>` | `Lists.List(u32)` |
| `template<class T, int N>`, `[T; N]` by a const generic | `struct Queue { items: [T; N] } where T in any, N in 1..=4096`, then `Queue(Order, 32)` ([numbers that types take](lang.md#a-number-that-a-type-takes)) |
| `fn f<T>(x: T)` | `fn f(x: T) where T in any`, or `in integer`, `in zeroed` ([groups](lang.md#functions-for-several-types)) |
| `JSON.parse(text)`, `serde`, `#[serde(rename = "by-id")]` | `r.read(&item)` of a `Json.Reader`, by the type of `item` alone, and `by_id: u32 as "by-id"` ([JSON](json.md)) |
| `include_str!("a.txt")` | `const text: [u8] = file("a.txt")`, and `Json.constant(file("a.json"))` for a value |
| `fn sort(v, less = null)`, an overload | `less: fn(a: T, b: T) -> bool = none`, and `if let rule = less { ... } else { ... }` in it. Only a block can be left out, and `rank(x)` gives a `u64` in the order of the type |
| `items.map(x => x + 1)` | `[for x in items { x + 1 }]` in constants, a loop elsewhere |
| `items.find(...)`, `indexOf`, `filter(...).length` | `first(for x in v where ...)`, `first_position(...)`, `count(...)`, `any(...)`, `all(for x in v { ... })` |
| `_mm256_movemask_epi8(...)`, `_mm256_shuffle_epi8`, `vpcompressb` | `positions(for b in block where b == ',')`, `look_up(table, b & 15)`, `pack(to, block, chosen)` over [blocks](lang.md#blocks) |
| `for (i = 0; i < n; i++)` | `for i in 0..n`, with `0..=n` for n too |
| `while (true)` | `while c bound 100 { ... }`: a loop says its limit, or `unbounded` outside of worlds |
| `"a" + b`, `` `${b}` `` | `Texts.Writer` puts pieces of text behind each other, and `written()` gives `none` if one did not fit |
| `Action[] actions = { walk, fire };`, `actions[i](m)` | `const actions: [fn(m: &Monster); 2] = [walk, fire]`, `actions[i](m = &m)`. State keeps `i`, never the function |
| `new`, `malloc` | `stack(S)` and `stack([u8; 64])`, or memory from an `Arenas.Arena` |

## What the checker wants to know

It proves that no index is out of range and no number too large. It refuses
what it cannot prove, so say what happens then:

```puck
fn third(v: [u32]) -> u32 { return v[2] else 0 }
fn middle(v: [u8], a: u64, b: u64) -> [u8] { return v[a..b] else "" }
fn next(n: u32) -> u32? { return n + 1 else none }
fn around(n: u8) -> u8 { return wrap(n + 1) }
fn capped(n: u8) -> u8 { return sat(n + 1) }
fn low(n: u64) -> u32? {
  if n < 1000 { return n }
  return none
}
```

- A condition proves things: behind `if i < length(v)`, `v[i]` needs no `else`.
- A type can say it: `n: u32 in 1..=8`, `-> u32 in 0..n`, `where at <= length(v)`.
- `else` stands for the whole expression before it, also for a failed conversion or a division by zero, and for the
  value that each way of a `match` or an `if` in it ends in: `a + (match n { 0 { b + 1 } else { v[n] } }) else 0`.
- A number changes its type by itself where it fits, else with `u32(x)`.

## Things that surprise

- `let a = stack(S)` makes a thing in place, and `a` stands for it. What holds
  arrays is not returned, and is passed by its address: `&a` for a function to fill.
- An [open type](lang.md#a-type-left-open) can itself be optional. A list of `u32?` gives `u32??` from
  `get`. The first `if let` finds the row and the second finds the number. A view inside an optional
  still depends on the lifetime of its memory.
- A view stays valid as long as its memory does. A function cannot return a
  view of its own `stack`, and none is used after `arena.reset(mark)`. A
  function that gives memory back says `ends of` or `ends of since to`.
- `x.f(y)` calls `f(x, y)` from the module that declares the type of `x`.
- A variant is written `.food(2)`, or `Sort.food(2)` where no type is known. `match` names every variant,
  or takes the rest of them with an `else`, as it does of numbers.
- `for x in v` gives values to read. To write, go by index: `for i in 0..length(v)`.
- `==` compares what views hold, not where they lie.
- `//` is for how, `///` for what an export does, with `[name]` as a link.
- World code has no floats, clocks or chance of its own. Chance comes from
  `random` sources, so each run with the same inputs ends the same.
