# Puck in one page

The `Shop` module demonstrates declarations, queries, mutation and tests. The
tables below compare common programming tasks with their Puck equivalents.
Use the [language reference](lang.md) for the full rules.

| To do this | Run |
|---|---|
| Check a source file or directory and run its test blocks | `puckc check <path>` |
| Find a declaration and its uses | `puckc ask Module.function` |
| Understand a diagnostic and see a correction | `puckc explain T011` |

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

The name `Lists.List` identifies an export of the `Lists` module. You can use
this qualified name without an `import` if the module is available. A local
declaration takes precedence over an implicit module name.

In the example, `reduce` receives a writable view of the list. A 50% discount
takes the price of the saw from 40 to 20. Integer division rounds the pie's
discounted price down to 2, so only the saw counts toward `worth` at a
minimum price of 3.

| Block | What the compiler checks |
|---|---|
| `example` | Every Boolean assertion must hold for the supplied values. |
| `property(a: u32, b: u32) { ... }` | The assertions must hold for generated inputs. |
| `identity(x: u32) { f(x = f(x = x)) == x when x > 0 }` | Both sides must agree for the tested inputs that satisfy the condition. |

An [identity with `=>`](lang.md#what-the-arrow-changes) authorizes the compiler
to replace the left side with the right. It must prove the identity or test
every input, up to 65,536. In `g(x = f(x = x)) == x via slow(x)`, `slow` also
provides an independent way to calculate the result of `f`.
Only [OperatorRules](../src/std/maths/operatorrules.puck) can define rewrites
for operators themselves, such as `x * a => x << log(a) when power(a)`.

## Common syntax

| Familiar notation | Puck |
|---|---|
| `x: int`, `float`, `string`, `char` | `i32`, `u8` to `u256`, `fixed64`, `bool`, `[u8]` for text, `'a'` is a `u8` |
| `let mut x`, `x++`, `x = y = 0` | `var x = 0`, `x += 1`, one assignment per statement |
| `a && b \|\| !c` | `a and b or not c` |
| `c ? a : b` | `if c then a else b` |
| `if (a) x = 1;` | `if a { x = 1 }`, always with braces and without semicolons |
| `switch (op) { case 0: case 1: f(); break; default: g(); }` | `match op { 0, 1 { f() } 0x40..=0x7F { h() } else { g() } }`, where one arm runs |
| `null`, `nil`, `Some(x)`, exceptions | `none` in a `T?`, and plain `x` |
| `x!`, `x?.y`, `x ?? 0` | `x else 0`, `let y = x else { return }`, `if let y = x { ... }` |
| `f(1, 2)` | `f(a = 1, b = 2)` in declaration order. In `x.f(y)`, `x` supplies the first argument and the one remaining argument can omit its name. |
| `struct S { a: u32, b: u32 }`, `S { a: 1 }` | members without commas, `S(a = 1, b = 2)` |
| `[]T`, `Vec<T>`, `&mut T` | `[T]` for a read-only view, `&[T]` for a writable view, `&T` for a writable reference |
| `List<u32>` | `Lists.List(u32)` |
| `fn f<T>(x: T)` | `fn f(x: T) where T in any`, or `in integer`, `in zeroed` ([groups](lang.md#functions-for-several-types)) |
| `JSON.parse(text)`, `serde`, `#[serde(rename = "by-id")]` | `r.read(&item)` on a `Json.Reader` uses the type of `item`. Use `by_id: u32 as "by-id"` to specify the [JSON](json.md) key. |
| `include_str!("a.txt")` | `const text: [u8] = file("a.txt")`, and `Json.constant(file("a.json"))` for a value |
| `fn sort(v, less = null)`, an overload | Only callbacks can be optional. Declare `less: fn(a: T, b: T) -> bool = none` and test `if let rule = less { ... } else { ... }`. For types with a [rank](lang.md#built-ins), `rank(x)` preserves order in a `u64`. |
| `items.map(x => x + 1)` | `[for x in items { x + 1 }]` in constants, a loop elsewhere |
| `items.find(...)`, `indexOf`, `filter(...).length` | `first(for x in v where ...)`, `first_position(...)`, `count(...)`, `any(...)`, `all(for x in v { ... })` |
| `_mm256_movemask_epi8(...)`, `_mm256_shuffle_epi8`, `vpcompressb` | `positions(for b in block where b == ',')`, `look_up(table, b & 15)`, `pack(to, block, chosen)` over [blocks](lang.md#blocks) |
| `for (i = 0; i < n; i++)` | `for i in 0..n` excludes `n`. Use `0..=n` to include it. |
| `while (true)` | `while c bound 100 { ... }` specifies an [iteration limit](lang.md#operators-and-loops). Node code can use `unbounded`. |
| `"a" + b`, `` `${b}` `` | `Texts.Writer` appends text. `written()` returns `none` if any part failed to fit. |
| `Action[] actions = { walk, fire };`, `actions[i](m)` | `const actions: [fn(m: &Monster); 2] = [walk, fire]`, `actions[i](m = &m)`. State keeps `i`, never the function |
| `new`, `malloc` | `stack(S)` and `stack([u8; 64])`, or memory from an `Arenas.Arena` |

## Range checks and failure

The checker must prove that each index is valid and each integer result
fits its destination. When it can't, specify what should happen. For example,
at `n = 255`, `around` wraps to 0 and `capped` saturates at 255.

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

- Inside `if i < length(v)`, the checker knows an unsigned `i` is a valid index for `v`.
- Express bounds in declarations with `n: u32 in 1..=8`, `-> u32 in 0..n` or `where at <= length(v)`.
- An [`else` fallback](lang.md#failure) can handle a failed conversion, division by zero or an invalid
  index. In `a + (match n { 0 { b + 1 } else { v[n] } }) else 0` it covers the whole sum,
  including each arm's final expression.
- Integers convert implicitly when their range fits. Use an explicit conversion such as `u32(x)`
  where required and handle failure if `x` might be out of range.

## Values, storage and simulation

- `let a = stack(S)` allocates an `S` on the stack. The name `a` refers
  to that storage. What holds arrays is not copied or returned: pass `&a`
  for a function to fill.
- [`T?`](lang.md#failure) represents a value or `none`. It can hold numbers, Booleans, enums and
  structs of these. A function can return `[T]?`. An optional struct cannot contain a view.
- A [view](lang.md#11-views) borrows memory. You cannot return a view of a function's local
  stack buffer or use a view after `arena.reset(mark)` releases its storage.
  A function declares which memory it releases with `ends of` or `ends of since to`.
- `x.f(y)` looks up `f` in the module that declares the type of `x`.
- Use `.food(2)` when the enum type is known and `Sort.food(2)` otherwise.
  A [`match`](lang.md#match) must cover every possible variant or number. Use `else` for the remainder.
- `for x in v` provides read-only values. To write, iterate over indices with `for i in 0..length(v)`.
- View equality compares lengths and contents.
- Use `//` for implementation notes and `///` for [documentation](lang.md#documentation).
  In documentation, `[name]` links to a declaration.
- Simulation uses [deterministic random sources](lang.md#random-draws) and excludes floats and clocks.
  Replaying the same build with the same seed and tick inputs reproduces simulation state.
  [Graphics passes](lang.md#passes) can use floating point.
