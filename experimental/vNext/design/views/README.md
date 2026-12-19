# Views: addresses that carry their length

A design, not built. 2,487 raw `load`s and `store`s stand in `src/` and nothing checks one. 1,095 are in the stub, the selector, std and the node,
which read what others made: views are for them. The rest are the GPU and OS modules', which mostly fill C structs, and §10 of `spec/lang.md`
(branch `vnext-types`) gives those named members.

It has bitten. `puck head <server> test <known> 0` copied `<known>` into a 256-byte buffer by `Http.put`, which takes no size. With 264
characters the copy ran into the path beside it, and the stub asked the server for the tail of `<known>` instead of `/c/test/head`. Only that
verb's command line reached it (law `stub/head-arguments`, fixed there), but nothing had said so, and `puckc` could not have.

## 1. The rules, as `spec/lang.md` would have them

```puck
module Fields
export struct Cut { before: [u8] after: [u8] }
struct Pair { key: u32 value: u32 }

// text up to its first stop, and what follows it; none without one.
export fn cut(text: [u8], stop: u8) -> Cut? {
  for i in 0..length(text) bound 4294967295 {
    if text[i] == stop { return Cut(before = text[0..i], after = text[i + 1..]) }
  }
  return none
}
export fn sum(data: [u8], last: &[u8; 4]) -> u32 {
  let count = load(u32, data) else { return 0 }
  let pairs = [Pair; count](data[4..]) else { return 0 }       // proved: the load above found 4 bytes
  var total: u32 = 0
  for i in 0..length(pairs) bound 65536 { total = wrap(total + pairs[i].value) }
  last[0] = u8(total & 255)
  return total
}
```

- **A view** `[u8]` is an address and how many elements lie there: numbers, enums, sets, structs or views. It only reads them. `&[u8]` writes
  them too, passes as `[u8]`, and is passed on as `&last`. Text, a table, an array in memory and `stack(64)` each give a view of themselves.
- `length(v)` is its elements, at most 2^47, and `size(v)` its bytes, so an index is counted without `wrap`.
- `v[i]` is an element, `v[a..b]` the part from `a` up to but not including `b`, `v[a..]` the rest. `Pair(v)` is the struct at the start of a
  view of bytes, and `load(u32, v)` the number there. `[Pair](v)` is as many whole ones as `v` holds, `[Pair; n](v)` exactly the first `n`.
- **Each is proved to lie inside, or has an `else`:** a value, or a block that leaves by `return`, `break` or `continue`. An `else` the compiler
  could do without is no error. Inside a longer expression it stands in parentheses. What is written to must be proved, by an `if` before it.
- **Proofs** are ranges, as for tables, and facts `a + k <= b` with `k` constant, between the function's own numbers, lengths and sizes.
  Comparisons, loops, `min`, adding a constant, parts, and an `else` that leaves each teach some. A bound holds when a chain of them adds up to
  it. Assigning a variable drops its facts, and a loop drops those of everything its body assigns. Memory is read each time, so take a view out
  of a struct by `let` first. A sum of two unknowns is not followed: take a part, and count from its start.
- **`T?`** is the result of a function that may have no answer, by `return none`. Its call needs an `else`. Nothing else has that type.
- `key: [u8; 32]` is a view whose length is in its type: a constant, or an earlier parameter (`count: u64, data: [u8; count]`).
- Bytes become structs of numbers, enums, sets and their arrays, never one that holds a `ptr`, a view or a `bool`.
- `address(v)` is the `ptr` a foreign call takes. `[u8; n](p)` of a `ptr` is the author's own claim, in node code alone, and the one thing here
  nobody checks. A view of a function's own `stack`, or one a call made from it, is not returned.

## 2. Five pieces, today and as views

**`Http.content_range`.** Today three steps like this one, each trusting the last, with 2^64 − 1 for "no number":

```puck
  let first = digits(value + at, wrap(count - at), used)
  at = wrap(at + load(u64, used))
  if first == 18446744073709551615 or at >= count or load(u8, value + at) != 45 { return false }
  at = wrap(at + 1)
```

As views there is no index, no `wrap` and no number that means something else. `Bytes.after(text, start) -> [u8]?` is what follows `start`.

```puck
struct Digits { value: u64 rest: [u8] }
fn digits(text: [u8]) -> Digits? {
  var n: u64 = 0
  while n < min(length(text), 19) bound 19 {
    if text[n] < 48 or text[n] > 57 { break }
    n = n + 1
  }
  let number = text[0..n] else { return none }            // the loop dropped what it knew of n: one compare
  let value = Bytes.number(number) else { return none }
  return Digits(value = value, rest = text[n..])
}
  // in content_range
  let numbers = Bytes.after(value, "bytes ") else { return false }
  let first = digits(numbers) else { return false }
  let dash = Bytes.after(first.rest, "-") else { return false }
```

**`Http.head`.** Today five inner loops move `line_end`, `colon`, `value` and `value_end` through one buffer, then `Bytes.copy(info + 40, v + 1,
wrap(count - 2))`. As views each line is cut from the rest, and the copy is proved to fit:

```puck
  while length(rest) > 2 bound 8192 {
    let line = Bytes.cut(rest, 13) else { return 3 }
    let field = Bytes.cut(line.before, 58) else { return 3 }
    let value = trimmed(field.after)
    if named(field.before, "etag") and length(value) >= 2 and length(value) <= 66 and value[0] == 34 and value[length(value) - 1] == 34 {
      for i in 0..length(value) - 2 { to.tag[i] = value[i + 1] }        // at most 64, and tag is [u8; 64]
    }
    rest = line.after[1..] else { return 3 }
  }
```

**`Pkm.check` and its tables.** Today `import_at(image, i)` is `image + 96 + u64(i) * 80`, right only for a caller that has compared
`tables(image)` with the length, and its fields are `load(u32, record + 64)`. As views the tables cannot be had without that compare:

```puck
  if length(image) < size(Header) { return 1 }
  let tables = image[size(Header)..]
  let imports = [Import; Header(image).imports](tables) else { return 1 }
  let exports = [Export; Header(image).exports](tables[size(imports)..]) else { return 1 }      // size(imports) <= size(tables), from above
  for i in 0..length(imports) bound 268435456 { if imports[i].zero != 0 { return 10 } ... }
```

**`Release`'s line reader.** Today `lines` is a `ptr` to pairs of `u64`, a start and a length, that the caller says has room for `capacity`,
and every reader adds `text` back on. As views a line is a view, so `lines` is `&[[u8]]`:

```puck
  while length(rest) > 0 bound 1048576 {
    let line = Bytes.cut(rest, 10) else { return 2 }
    if length(line.before) == 0 or line.before[length(line.before) - 1] == 32 { return 9 }
    if n >= length(lines) { return 1 }
    lines[n] = line.before
    n = n + 1
    rest = line.after
  }
```

**`Xxh3.accumulate`.** Today three `ptr`s and a count. As views the test that ends the loop is the bounds check, and constants prove the
rest: `n` is at most 15, so the secret's part begins at 121 at most and has at least 71 bytes for the 64 of `Words`.

```puck
struct Words { w: [u64; 8] }
fn accumulate(lanes: &Lanes, stripes: [Words], from: u64, odd: u64) {
  for n in from..16 {
    let d = stripes[n - from].w else { break }
    let k = Words(secret[n * 8 + (odd & 1)..]).w
    lanes.a[0] = wrap(lanes.a[0] + d[1] + cross(d[0] ^ k[0]))             // and seven more
  }
}
```

**`Reader`.** Today a read past the end gives 0 and sets `stopped`, which the node asks in 32 places and may forget in a 33rd. With `T?` it cannot be
left out, and one read takes a record's whole fixed part, whose fields constants then prove:

```puck
export struct Cursor { rest: [u8] }
export fn next(r: &Cursor, count: u64) -> [u8; count]? {
  let rest = r.rest
  let part = rest[0..count] else { return none }
  r.rest = rest[count..]
  return part
}
    // in Inputs.read, each event: two questions, where five reads and one `stopped` were
    let event = Reader.next(&r, 46) else { return 3001 }                // port, sender, sequence, length
    let body = Reader.next(&r, u64(load(u32, event[42..]))) else { return 3001 }
```

So past the end is an answer, not a check. Every `else` above but one is a refusal its format asks for or a loop's end. The one is
`text[0..n]` in `digits`.

## 3. What crosses

- **An export** takes a view as two integer arguments, address then length, and one with its length in its type as the address. A view result
  or a `u32?` takes `rax` and `rdx`; the length of `none` is −1, which no view has. `Cut?` needs what `abi.md` §1 lets only a module's own
  functions do, further results in slots the caller makes. A signature's text then lists its results, and an interface records the
  element, whether it writes and where the length comes from, so two sides that disagree have different hashes.
- **The OS** keeps its scalars. One function for each call in the OS module takes the view and gives `address(v)` and `u32(length(v))`. What
  the OS answers is data: `buffer[0..got] else { return none }`.
- **A fact does not cross a call.** A length in the type does, which is why `next` says `[u8; count]`.

## 4. What it costs

An `else` that leaves is one compare and one branch not taken. I wrote both forms in today's language, each `else` as its compare, and timed
them (i5-8400, 5% load, the median of 61 trials, lowest and highest of three runs):

| Nanoseconds | Today | As views |
|---|---|---|
| A 286-byte response head | 1,563 to 1,569 | 1,860 to 1,868 |
| `Xxh3.hash` of 4 KiB | 583 to 586 | 696; 667 to 669 with the addresses stepped |

Both parsers answered alike on 200,001 heads, all but one damaged. The compares are not what costs. Today's compiler keeps a `break` as a
number it tests up to three times a turn, and what goes round a loop on the stack. By hand `accumulate`'s lanes stay as they are, its loop has 6
instructions where today's has 13, and `Bytes.cut` takes 5 a byte where the loop of today's `digits` takes 36:

```
stripe: cmp  rsi, rdx          ; stripes[n - from] else { break }        next:  cmp  byte [rdi + rax], dl     ; text[i], proved
        jae  done                                                                je   found
        ...                    ; eight lanes, [rsi + 8i] and [rcx + 8i]          inc  rax
        add  rsi, 64                                                             cmp  rax, rsi                 ; i < length(text)
        add  rcx, 8                                                              jb   next
        cmp  rcx, r9           ; n in from..16
        jne  stripe
```

**What the compiler learns.** (1) A type that is two values, or one when its length is in the type. (2) Facts beside the ranges in `Flow`, dropped and
joined where those are, and searched as a graph. (3) `else` and `T?`, which become PIR's `if` and one more result. (4) Signatures with several results.
(5) A PIR fact `within %i, %n` that makes no code and stops the interpreter when it is false, so the laws that put other proofs to it put
these too: a wrong proof would be a hole, not a wrong number. The loops are the next compiler job's, with or without views.

## 5. Where it comes from

| Design | Taken | Left |
|---|---|---|
| [Wuffs](https://github.com/google/wuffs/blob/main/doc/note/facts.md) | an access is proved or refused; facts from named places only; no solver, so every compiler answers alike | naming each step's axiom; stating what a loop keeps (`inv`), which would save one compare above |
| [ABCD](https://homes.cs.washington.edu/~bodik/ucb/research/pldi00.html), [Pentagons](https://microsoft.com/en-us/research/wp-content/uploads/2009/01/pentagons.pdf) | `a + k <= b` as a graph searched on demand; order beside intervals, which proved 83% of mscorlib's accesses | sums of two unknowns, which take the dearer octagons |
| [Ada](http://www.ada-auth.org/standards/12rm/html/RM-4-1-1.html) and SPARK | a length that belongs to the value; slices | an exception where a check fails; proof by a solver |
| [Rust](https://doc.rust-lang.org/std/primitive.slice.html) | two words; one kind that reads and one that writes; `let … else` | a panic on `v[i]`; lifetimes |
| [Zig](https://ziglang.org/documentation/master/) | `T?` and its `orelse` | a check that depends on how it was built |
| [Cyclone](https://www.cs.cornell.edu/Projects/cyclone/online-manual/main-screen003.html), [Checked C](https://github.com/checkedc/checkedc-fork/wiki/Bounds-declarations) | a length that is another parameter (`@numelts`, `count(n)`); plain pointers at the edge | arithmetic on a pointer with bounds; a check that stops the program |

`cut` is Go's [`strings.Cut`](https://pkg.go.dev/strings#Cut).

## 6. What it would not catch

- **A wrong claim.** `[u8; n](p)` is believed, and so is each `load` and `store` through a `ptr`. A law would count both by module and let the numbers only fall.
- **Memory that is gone:** a view of an object after `host.release`, or of a `stack` that a callee kept in a struct. Only returning one is refused.
- **The wrong place inside.** `event[34..]` for `event[42..]` is proved, and so is a field nobody wrote, or one left from the line before.
- **A `bound` that is too small.** The loop stops there and says nothing: `Bytes.equal` finds two texts equal that differ after 4 GiB. Once lengths are
  known, a `bound` below one could need an `else` too. I would do that second.
- **Two threads.** A view in memory is two words, so a reader can meet one's address with another's length. What threads share stays numbers.
- **Bytes that change after they are checked.** The length is a copy and cannot.
- **Overlap.** `choice.md` 20 forbids writing through one argument what another reads, and `puckc` does not check it yet.

## For the attack

1. Can a chain of facts prove something false: across `wrap`, a signed number made unsigned, or a `var` that an inner loop assigns?
2. Does an access's `else` read wrongly beside the `else` of `if` and of `match` (§10)?
3. Is `[u8; count]` worth its place? Without it a second question follows each `Reader.next`, one that cannot fail.
