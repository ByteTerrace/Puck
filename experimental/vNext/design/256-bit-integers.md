# `u256` and `i256`

Not built yet. This page shows how they would read in five programs, and asks what is open. No compiler has checked them as they stand, since the type does not exist. With narrower types in its place, programs 1, 3, 4 and 5 pass the check of today.

## What works today

- `+`, `-` and `*` are exact up to 256 bits inside a comparison: `a * b < c * d`. The limit counts a sign bit, so the full range of two `u128` factors is refused, although their product fits 256 bits.
- Such a value has no type. It cannot be named, returned, stored or divided.
- Two modules of std work around that by hand: `struct Big` in `powers.puck` and `struct Wide` in `segments.puck`, each with its own product, comparison and tests.

## Five programs

### 1. A comparison that is asked once and answered three ways

`Segments.beyond_root` needs the sign of `s * a^2 - c^2`, of up to 243 bits. Today it is ten lines on top of `struct Wide`, its `product` of eleven lines and that function's tests.

```puck
fn beyond_root(s: u128 in 0..=1 << 97, a: u128 in 0..=1 << 73, c: u128 in 0..=1 << 119) -> i32 in -1..=1 {
  let left: u256 = s * a * a
  let right: u256 = c * c
  return if left > right then 1 else if left < right then -1 else 0
}
```

### 2. A power that a loop builds up

`Powers.raised`, today with `struct Big`, `times` and `above`. The callers compare the results with `<=`.

```puck
// x^count * (2^62)^grids. Callers keep count + grids at 4 or less, so that it fits.
fn raised(x: u64, count: u32 in 0..=4, grids: u32 in 0..=3) -> u256 {
  var n: u256 = 1
  for _ in 0..count { n = wrap(n * x) }
  return n << (62 * grids)
}
```

### 3. Arithmetic modulo a number of 128 bits

```puck
fn product(a: u128, b: u128, n: u128 in 1..) -> u128 { return mul_wide(a, b) % n }

fn power(base: u128, exponent: u128, n: u128 in 1..) -> u128 {
  var result: u128 = 1 % n
  var square: u128 = base % n
  for bit in 0..128 {
    if (exponent >> bit) & 1 == 1 { result = product(a = result, b = square, n = n) }
    square = product(a = square, b = square, n = n)
  }
  return result
}
```

### 4. A board of 16 by 16 cells in one number

One tick of the Game of Life for all 256 cells at once. Cell `x, y` is bit `16 * y + x`. Cells outside the board are dead.

```puck
const row = 16
// Bit 0 of each row: 2^256 - 1 is 2^16 - 1 times this number.
const first_column: u256 = ~u256(0) / ((1 << row) - 1)
const last_column: u256 = first_column << (row - 1)

fn next(cells: u256) -> u256 {
  let west = (cells & ~last_column) << 1
  let east = (cells & ~first_column) >> 1
  // Each cell and its two neighbours in the row, counted in two bits.
  let one = west ^ cells ^ east
  let two = (west & cells) | (east & (west ^ cells))
  // The same for the rows above and below, added up.
  let (up, down) = (one << row, one >> row)
  let ones = up ^ one ^ down
  let carry = (up & one) | (down & (up ^ one))
  let (up_two, down_two) = (two << row, two >> row)
  let half = up_two ^ two ^ down_two
  let twos = half ^ carry
  let (four, more) = ((up_two & two) | (down_two & (up_two ^ two)), half & carry)
  // Three cells of the nine, or four with the one in the middle.
  return (ones & twos & ~(four | more)) | (cells & ~ones & ~twos & (four ^ more))
}
```

### 5. A set in the state, saved and shown

```puck
const rooms = 256
state {
  visited: u256 = 0
  here: u32 in 0..rooms = 0
}

tick {
  visited = visited | (1 << here)
  if ~visited == 0 { visited = 0 }
  here = min(tzcnt(~visited), rooms - 1)          // The first room that nobody has seen.
}

example { popcount(u256(0xB) << 200) == 3 }
every(a: u256, b: u256 in 1..) { wrap(a / b * b) + a % b == a }
```

A save, a hash and a recording hold four words of 64 bits, the lowest first. `why` and messages print the number in decimal.

## How it would be built

A `u256` is four `u64` values below the front end, the same form that comparisons past 128 bits use now. There is no second one, and PIR, the interpreter and the verifier need no new type. As an argument it takes four integer registers and as a result `rax rdx rcx rsi`, as a struct of four `u64` does.

## Rules that follow from the other types

- Two integers meet in the type of one of them, if it holds every value of the other: a `u128` beside a `u256` is a `u256`, and any `u128` or `i128` beside an `i256` is an `i256`. Else one is converted (`T001`). A comparison takes them as they are.
- `+`, `-` and `*` have to fit, or stand in `wrap` or `sat`, or have an `else`.
- Shaders refuse the types and say so. There are no vectors of them.

## Open questions

1. **When does a number get 256 bits by itself?** My answer: only next to one that has them, or in a place declared so. `let n = a * b` of two `u128` stays refused, and the message offers `let n: u256 = a * b`. An author then sees where wide arithmetic begins. The other way is that such a `let` is a `u256` at once.
2. **Alignment in state and structs: 8 or 32 bytes?** All other numbers are aligned to their own size. My answer: 8. The words are read one by one, so 32 bytes would gain nothing and cost up to 24 bytes of padding.
3. **May they cross between modules?** An exported function cannot take a `u128` today (`T017`). For the author of a library that is a surprise, and it would be a larger one here. My answer: allow both widths. It changes what an interface may contain, so it is a change of format.
4. **`/` and `%` of any two 256-bit numbers?** They are far slower than the rest, since the processor has no instruction for them. My answer: yes, as for the other types, and `puckc ask` shows the price. The case of a divisor of 128 bits or less gets a way of its own.
5. **Should `whole` and `unsigned` in `where T in ...` include them?** My answer: yes, if every function of std that says so holds for them; `bits(T)` is then 256. `Wholes.lcm` of `u128`, `gcd` and `inverse` gain by it.
6. **Exact formulas past 256 bits?** My answer: no. `a * b < c * d` of two `u256` each would need 512 bits, eight words, and a line that looks cheap would cost dozens of multiplications. It stays refused, with a message. One thing changes: a sum or product that cannot be negative may use all 256 bits.
7. **What are they not for?** My answer: not the counter of a `for`, an index, the type under an `enum`, or `random`. Convert first. None of them has come up; each can be added when it does.
