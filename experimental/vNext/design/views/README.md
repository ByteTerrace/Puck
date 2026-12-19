# Views: addresses that carry their length

Built: `spec/lang.md` §11 has the rules, `bootstrap/Compiler/Front/Checker.Views.cs`, `Facts.cs` and `Escapes.cs` the checker, and this says why. It answers the [review](https://github.com/ByteTerrace/Puck/blob/views-review/experimental/vNext/design/views/review.md), whose
12 changes are listed at the end. The programs that must not pass came first: [`wrong/`](wrong) has 46, each with the answer it must get on its first line (laws `front/wrong-views/`). The six pieces of §4
stand whole in `bootstrap/Laws/Views` and run (laws `views/`).

2,487 raw `load`s and `store`s stand in `src/` and nothing checks one. 1,095 are in the stub, the selector, std and the node, which read what
others made: views are for them. The rest are the GPU and OS modules', which mostly fill C structs, and §10 of `spec/lang.md` (branch
`vnext-types`, which this builds on) gives those named members.

It has bitten. `puck head <server> test <known> 0` copied `<known>` into a 256-byte buffer by `Http.put`, which takes no size. With 264
characters the copy ran into the path beside it, and the stub asked the server for the tail of `<known>`. Only that verb's command line reached it
(law `stub/head-arguments`, fixed there), but nothing had said so, and `puckc` could not have. §4 begins with that function.

## 1. What a view is

```puck
module Fields
export struct Cursor { rest: [u8] }
struct Pair { key: u32 value: u32 }

// The text up to the next stop, which the cursor then passes; none without one.
export fn until(r: &Cursor, stop: u8) -> [u8]? {
  let text = r.rest
  for i in 0..length(text) bound 4294967295 {
    if text[i] == stop {
      r.rest = text[i + 1..]
      return text[0..i]
    }
  }
  return none
}
export fn sum(data: [u8], last: &[u8; 4]) -> u32 {
  let count = load(u32, data) else { return 0 }
  let pairs = [Pair; count](data[4..]) else { return 0 }
  var total: u32 = 0
  for i in 0..length(pairs) bound 4294967295 { total = wrap(total + pairs[i].value) }
  last[0] = u8(total & 255)
  return total
}
```

- **A view** `[T]` is an address and how many `T` lie there: numbers, bools, enums, sets, structs, arrays, addresses or views. It only reads them.
  `&[T]` writes them too, and is passed on as `&last`. It passes as `[T]` of the same `T`, so never as `&[[u8]]` where it is `&[&[u8]]` (`T001`).
  What is reached through a view that only reads only reads (`N011`).
- `length(v)` is its elements and `size(v)` its bytes. **A view is never over 2^47 bytes**, whoever makes it, so neither wraps, and `length(v) + 1` needs no proof.
- `[T; N]` as a parameter is a view of exactly `N`, a constant, and passes as its address alone. Any view proved to have `N` elements passes as one.
- **Where they come from.** Text (without its final zero), a constant table, and an array in a struct or in state give a view of themselves.
  `stack([u64; 8])` is a zeroed `&[u64; 8]` and `stack(Cursor)` a zeroed `&Cursor`, so a view nobody wrote has length 0. `stack(64)` stays a `ptr` until
  no module uses it.
- **Reading and writing.** `v[i]`, `v[i].key` and `v[i].key = x` are an element's. `&v[i]` is a `&T`. `v[a..b]` is the part from `a` up to but not including `b`,
  `v[a..]` the rest, and a part of `&[T]` still writes.
- **Bytes.** `load(u32, v)` and `store(u32, v, x)` take the number at the start of a view of bytes, little-endian, at any address. `[T; n](v)` is a view of
  the first `n` `T` in it and `[T](v)` of as many whole ones as it has; `v` must begin at a multiple of `T`'s alignment, and `n` is compared with `size(v) / size(T)`, which
  cannot wrap. `&[T; n](v)` writes. Atomics take an element of a `[T]`, never bytes. `[u8](v)` is the bytes of a `v` whose `T` has no padding, `ptr` or view,
  since an address differs from run to run. `&[u8](v)` writes them, and only where `T` is what bytes may become.
- **What bytes may become** (`T031`): whole numbers, enums, sets, and arrays and structs of them, since every pattern of bits is one. A `bool`, `fixed`,
  `fixed32`, `snorm16`, `ptr` or view is not, and `Struct(p)` is refused for a struct that holds a view.
- **`claim([T], p, n)`** makes a view of an address: the author's word, in node code alone, that `n` of them lie there. A count that could pass
  2^47 bytes needs the `else` below. `address(v)` gives the address back for a foreign call.
  They are the two ways out of the rules, so a law counts both by module and lets the counts only fall.

**Each access is proved to lie inside, or its `let` or assignment has an `else`.** The `else` is a block that leaves by `return`, `break` or `continue` (`A011`).
It answers for every access to the left of it, in order, and for every call there that may have no answer. Nowhere else is an access checked: what a
condition, an argument or a `store` reaches must be proved (`R011`, and `R012` for a part whose ends may cross). An `else` the compiler could do without is no error.

**`T?`** is the result of a function that may have no answer, by `return none`. Its call stands in a `let` or an assignment with an `else` (`T032`). Nothing else has that type.

## 2. What is proved, and how

Ranges, as for tables today, and beside them facts `a + k <= b`, where `k` is an exact whole number of any size and `a` and `b` are names: the function's
own whole numbers, a `for`'s counter and its end, and `length` and `size` of its own views. Values in memory are no names: take one out by `let`.

| | Learns |
|---|---|
| `let x = y + k`, `y - k`, or `y` converted to a type that holds it | `x` equals it, both ways |
| `let x = min(y, z)`, `max(y, z)`, `y - z` | `x <= y` and `x <= z`; the other way; `x <= y` |
| `<` `<=` `>` `>=` `==` in `if`, `while`, `and`, `or`, `not` | what holds on each side. `a < min(y, z)` gives both |
| `for i in a..b` | `a <= i` and `i + 1 <=` the end, a name of its own that equalled `b` when the loop began |
| an access proved or past its `else` | that it lay inside: `a <= b` and `b <= length(v)`, `size(T) <= length(v)` |
| `let p = v[a..b]`, with `a` constant | `length(p) + a <= length(v)`, and equal to `b` where `b` is a name |
| `[T; n](v)` | `length` is `n`, and its `size <= length(v)` |

- **Only proved arithmetic teaches.** What stands in `wrap` or `sat` does only where its ranges show that there was nothing to wrap.
- **Forgetting.** An assignment drops what was known of the name. A loop first drops what was known of every name its body assigns, loops inside it
  included, and only then learns its condition or its counter. Nothing is learned from a loop's having ended, since its `bound` may have ended it.
  Where two ways meet, a fact stays if both had it, with the lesser `k`.
- **Asking.** `a + k <= b` is proved by a chain of facts from `a` to `b` whose sum is at least `k`. The search takes as many rounds as there are names.
  If a round more would still improve a sum, the facts contradict each other, and nothing is proved. Every compiler therefore answers alike.
- **An index** `i` needs `0 <= i` and `i + 1 <= length(v)`; a part needs `0 <= a <= b <= length(v)`. `a - b` of unsigned numbers is proved by `b <= a`, so `R001` asks the facts too.
- A sum of two unknowns is not followed. Take a part, and count from its start.

## 3. Where a view may go

- **A place** is a view whose elements hold views (`&Cursor`, `&[[u8]]`) or whose type says its length (`&T`, `[T; N]`). It stands in a parameter, or in a `let`
  that names a `stack`, a `claim`, another place or a part of one, and nowhere else (`T026`, which now allows the parameter alone): not in a `var`, in
  memory, in a result or behind an `if`. So a place has one origin whichever way the code ran, a buffer of this function or its caller's. And memory holds
  only views that carry their length, whose zero is empty.
- **A buffer ends with its function** (`E011`). A view is *the stack's* if it may be a `stack(...)`, a part of one or an array in one, what was ever stored in a
  buffer that such a view was stored in, or the result of a call that was given one. It is not returned, and not stored in a place that is not this
  function's buffer. A call may store whatever it is given, with the arrays in a place it is given, in every writable place it is given. So if any of
  that is the stack's, each such place that can hold a view must be a buffer of this function, and holds the stack's from then on. `put(&box, stack([u8; 64]))` is therefore
  refused where it is called, whatever `put` does, and `box.view = text` inside `put` is right. This is one bit for each name of a view and for each
  buffer, whatever the order of statements, and nothing about it stands in an interface.
- **Not in state, inputs, constants or cells** (`T008`), so what threads and releases share holds no view. Nor does a `foreign` signature, the stub's `foreign puck`
  included (`T012`): those calls pass an address and a count, and who receives them claims.
- **An export** takes a view as two integer arguments, address then length, and a `[T; N]` as one. Its result is at most two registers: a number, a view,
  a number with `?`, or a `[T]?`, where `none` is the length −1, which no view has. A wider result, such as a struct of two views, stays inside its module,
  and a cursor does its work across one. The interface records the element and whether it writes, so two sides that disagree have different hashes.
  `spec/abi.md` §1 will say: a view's length at an export is the caller's promise, and its checker kept it.
- **Effects.** Reading through a view is `pure`, so a tick may call what only reads. Writing through one, `stack`, `claim` and `address` are node's, as `store` is now.
  So are `[T; n](v)` and `[T](v)` for a `T` aligned to more than 1: their answer depends on where the bytes lie, and two machines need not
  agree on that (`E002` in a tick). `load` asks nothing.
  A compiler that moves or joins calls must treat one with a view as a read of memory; ours moves none.
- A shader has no views: its buffers are indexed as now.

## 4. Six pieces

**`Http.put`.** Today it copies up to 65,536 bytes to wherever `at` says, and gives the new length. As a writer it adds a text whole or not at all, and the only way
to what was written asks whether everything fitted, so it cannot be forgotten:

```puck
export struct Writer { to: &[u8] used: u64 full: bool }
export fn put(w: &Writer, text: [u8]) {
  let to = w.to
  let used = w.used
  let room = to[used..] else { return }                  // never so, and written says none if it is
  if length(text) > length(room) {
    w.full = true
    return
  }
  for i in 0..length(text) bound 4294967295 { room[i] = text[i] }
  w.used = used + length(text)
}
export fn written(w: &Writer) -> [u8]? {
  if w.full { return none }
  let text = w.to[0..w.used] else { return none }
  return text
}
    // in head_of: 264 characters of known now end here, and nothing is sent
    let extra = stack(Bytes.Writer)
    extra.to = stack([u8; 256])
    Bytes.put(&extra, "If-None-Match: \"")
    Bytes.put(&extra, known)
    Bytes.put(&extra, "\"\r\n")
    let lines = Bytes.written(&extra) else { return 8 }
```

**`Http.head` and `content_range`.** Today five inner loops move `line_end`, `colon`, `value` and `value_end` through one buffer, and the range's three numbers are read with
2^64 − 1 for "no number". `Bytes.follows(&r, text)` passes `text` if the cursor is at it:

```puck
fn digits(r: &Cursor) -> u64? {
  let text = r.rest
  var n: u64 = 0
  while n < min(length(text), 19) and text[n] >= 48 and text[n] <= 57 bound 19 { n = n + 1 }
  let value = Bytes.number(text[0..n]) else { return none }              // nothing is known of n after its loop: one compare
  r.rest = text[n..]
  return value
}
  // in content_range
  let first = digits(&r) else { return false }
  if not Bytes.follows(&r, "-") { return false }
  // in head
  while length(r.rest) > 2 bound 8192 {
    let field = stack(Cursor)
    field.rest = Bytes.until(&r, 13) else { return 3 }
    if not Bytes.follows(&r, "\n") { return 3 }
    let name = Bytes.until(&field, 58) else { return 3 }
    let value = trimmed(field.rest)
    if named(name, "etag") and length(value) >= 2 and length(value) <= 66 and value[0] == 34 and value[length(value) - 1] == 34 {
      let tag = value[1..length(value) - 1]
      for i in 0..length(tag) { to.tag[i] = tag[i] }                     // at most 64, and to.tag is [u8; 64]
    }
  }
```

**`Release`'s line reader.** Today `lines` is a `ptr` to pairs of `u64` that the caller says has room for `capacity`, and every reader adds `text` back on.

```puck
fn split(text: [u8], lines: &[[u8]]) -> u64? {
  let r = stack(Cursor)
  r.rest = text
  var n: u64 = 0
  while length(r.rest) > 0 bound 1048576 {
    let line = Bytes.until(&r, 10) else { return none }
    if length(line) == 0 or line[length(line) - 1] == 32 or n >= length(lines) { return none }
    lines[n] = line
    n = n + 1
  }
  return n
}
```

**`Pkm.check` and its tables.** Today `import_at(image, i)` is `image + 96 + u64(i) * 80`, right only for a caller that has compared `tables(image)` with the length.
Here there is no table without that compare, and the same `else` covers an image that lies out of line:

```puck
  let header = [Header; 1](image) else { return 1 }
  let tables = image[size(Header)..]
  let imports = [Import; header[0].imports](tables) else { return 1 }
  let exports = [Export; header[0].exports](tables[size(imports)..]) else { return 1 }
  for i in 0..length(imports) bound 268435456 { if imports[i].zero != 0 { return 10 } ... }
```

**`Xxh3.accumulate`.** The loop's condition is the bounds check, so it has no `else` at all. `n` is at most 15, so `k` begins at 121 at most of the secret's 192 bytes,
has 71 or more, and is read by `load`, since 121 is no multiple of 8:

```puck
fn accumulate(lanes: &[u64; 8], stripes: [u8], from: u64, odd: u64) {
  var rest = stripes
  var n = from
  while n < 16 and length(rest) >= 64 bound 16 {
    let k = secret[n * 8 + (odd & 1)..]
    let d0 = load(u64, rest)
    let d1 = load(u64, rest[8..])
    lanes[0] = wrap(lanes[0] + d1 + cross(d0 ^ load(u64, k)))
    lanes[1] = wrap(lanes[1] + d0 + cross(d1 ^ load(u64, k[8..])))        // and six more
    rest = rest[64..]
    n = n + 1
  }
}
```

**`Reader`.** Today a read past the end gives 0 and sets `stopped`, which the node asks in 32 places and may forget in a 33rd. Inside one function the cursor is a `var`,
and one question takes a record's whole fixed part, whose fields constants then prove:

```puck
    let head = rest[0..46] else { return 3001 }                           // port, sender, sequence, length
    let event = rest[46..46 + u64(load(u32, head[42..]))] else { return 3001 }
    rest = rest[46 + length(event)..]
    let sequence = load(u64, head[34..])
```

**What they ask for nothing.** Three `else`s in these can never be taken: in `put`, in `written`, and the compare in `digits`. The review rewrote the whole of `Release.manifest` and found 3 of
26 accesses like that. `gpu.puck`'s extension list has none, once `stack([ptr; 8])` exists.

**`src/node/plans.puck` is not converted.** There 37% of the accesses would need an `else` for what its own first pass proved: `order[i] < length(blocks)`, or
that three sections fit in the plan. Those facts join two fields of a struct, and a function's facts end with it. As a later step a struct could state them:
`struct Plan { blocks: &[Block] order: [u32 below length(blocks)] ... }`. The compiler would ask for the proof where `order` is stored, and give it
wherever an element is read. It needs fields that nothing assigns once the struct is whole, or a later `blocks = ...` would make the old promise false, and that is
why it is no part of this version. Until then `Plan` keeps its addresses.

## 5. What it costs

An `else` that leaves is one compare and one branch not taken. Both forms stand in today's language in [`measured/`](measured), each `else` as its compare, and `Program.cs` there times
them (i5-8400, 4 to 5% load, the median of 61 trials, lowest and highest of three runs):

| Nanoseconds | Today | As views | Today, new compiler | As views, new compiler |
|---|---|---|---|---|
| A 286-byte response head, every search ended by its loop's condition | 1,540 to 1,547 | 1,045 to 1,047 | 610 to 628 | 495 to 501 |
| The same, `until` leaving its loop by `return`, as §1 has it | 1,552 to 1,555 | 1,846 to 1,873 | 605 to 609 | 481 to 485 |
| `Xxh3.hash` of 4 KiB, no `break` in either | 590 to 597 | 662 | 387 to 421 | 465 to 469 |

The new compiler is `vnext-codegen` at `e001ba9c99`, which has not landed. Both parsers answered alike on 200,001 heads, all but one damaged, under both.

- **The head.** Under the old compiler the second row paid 800 ns for leaving a loop early, a number tested up to three times a turn. The new one jumps, and the
  views are a fifth faster either way. Text carries its length, which today's `named` measures again at every header: the view parser made to do so took 1,702 in the first row and not 1,045.
- **The hash** is behind for a reason of the compiler's. `secret[n * 8 + (odd & 1)..]` is a table's address with an index, and the loop makes that address again for each of
  the eight lanes, and `odd & 1` again each turn. With `k` carried round the loop by hand it takes 401 to 402, against 387 to 388.

**What the compiler learned.** (1) A type that is two values, or one when its length is in the type. (2) Facts beside the ranges in `Flow`, joined and dropped where those are.
(3) `else` and `T?`, which become `if`s before the statement, in the order it is written: the lowering has nothing new but an expression that keeps a value first. (4) Exports with two results, which
`spec/abi.md` §1 had and the compiler did not. (5) Where a view of a buffer goes, after the code is checked. (6) PIR writes one address, `null`, and simulation may name a table.

**Who doubts the proofs.** The 46 are the holes that somebody thought of. `front/views-hold` grows random functions a statement at a time: what the checker refuses is left out, and every
access it proved is put to its values in the interpreter, at the last element as often as chance and the writer make it. It then compares the code with the interpreter. A wrong proof is a hole and not a wrong number, so this
one counts: 80 programs ask some 9,500 proved accesses, some 1,600 with nothing to spare.

## 6. What it would not catch

- **A wrong `claim`**, and each `load` and `store` through a `ptr` that is left.
- **Memory that is gone:** a view of an object after `host.release`.
- **The wrong place inside.** `head[34..]` for `head[42..]` is proved, and so is a field nobody wrote, or one left from the line before.
- **A `bound` that is too small.** The loop stops there and says nothing: `Bytes.equal` finds two texts equal that differ after 4 GiB. Once lengths are known, a
  `bound` below one could be refused. I would do that second.
- **Overlap.** `choice.md` 20 forbids writing through one argument what another reads, and `puckc` does not check it yet.
- **Right programs it refuses:** one that passes a buffer of its own as scratch beside the caller's cursor (`E011`), and one that steps a `var` through a table of texts
  (`T026`), which an index does. None of the six pieces does either.

## The first module: `src/stub/http.puck`

The stub's channel client reads what a network sends, so it came first. It answers as it did: behind a scripted network and store the old file and the new one gave the same
answers, sent the same bytes and stored the same bytes in 600,000 cases of random addresses, names, damaged heads, ranges and receive sizes.

| | before | as views |
|---|---|---|
| lines, and lines of code | 366, 312 | 345, 280, and what `std.Texts` has for every module |
| `load` and `store` | 74 | 0 |
| `wrap` | 39 | 4 |
| "no number" as 18446744073709551615 | 4 | 0 |
| `claim` | none to count | 3 |
| a head of 286 bytes read | 1,006 to 1,024 ns | 701 to 703 ns |
| the same, functions on 32-byte lines | 1,068 to 1,080 ns | 776 to 780 ns |
| a head's request written, up to the send | 993 to 998 ns | 877 to 889 ns |
| the same, functions on 32-byte lines | 1,058 to 1,082 ns | 604 to 610 ns |

Intel i5-8400, medians of 61 trials, the lowest and highest of three runs; each request also zeroes its 16 KiB connection. Copying a body costs the same. It seemed a third slower
until functions began on 32-byte lines: the loop has the same bytes in both, and where its jump meets such a line it is slow, as Intel's JCC erratum says of this processor. The
emitter puts functions on 16-byte lines today.

**What is better.** The 128 bytes of a response had their offsets in a comment, and are a struct now. Every buffer had a size to be trusted (80, 128, 256, and 3,800 of 4,096) and is one
writer now: what does not fit is refused, where `puck head` once overran. A read past a text's end is not a thing the file can say.

**What is left to trust.** Three `claim`s, each where a caller still has a bare address: its texts (`given`), an object's 32-byte name (`ask`), and the memory a body goes to
(`read_body`). They go when `stub.puck` and `Os.reserve` have views. `front/claims-only-fall` counts them, and every view or table given up for its address, by module.

**What is clumsy,** worst first:

1. *A function's promise about its result is lost.* `next` gives at most `most` bytes, and its callers must ask again: a branch in `read_body` and a `sat` in `store_body` that
   never matter. `min(Bytes.length(p, 4096), 4096)` is the same.
2. *An `else` that cannot happen still has to say something.* In `next`, `return none` reads as "the connection ended" and stands for "the buffer's marks are in order". A struct
   cannot say that its `filled` is at most its buffer's length, so `min(c.filled, 16384)` stands twice too.
3. *A loop's end teaches nothing,* so `decimal` counts digits that it proved to be there and then needs an `else` to cut them off.
4. *A buffer may not go beside a writer,* even where the writer could not keep it: `put_number(&w, n)` makes its digits in a buffer and must add them one at a time. A `[u8]` never
   becomes a `&[u8]`, so a place whose views all write cannot keep a view that only reads. The rule could say so.
5. *A cursor or a writer begins in two statements,* `let r = stack(Texts.Cursor)` and then `r.rest = value`: seven times here.
6. *There is no copy from a view to a view:* three loops, one of them in `Texts`.
7. *Numbers in memory have no name,* so `let filled = c.filled` comes before each use that has to be proved.
8. *Nothing empties a struct through its reference,* so a response must say nothing when it is handed in, which is said in words.

A view of `next`'s is overwritten by the call after it, and only a comment says that.

## 7. Where it comes from

| Design | Taken | Left |
|---|---|---|
| [Wuffs](https://github.com/google/wuffs/blob/main/doc/note/facts.md) | an access is proved or refused; facts from named places only; no solver, so every compiler answers alike | naming each step's axiom; stating what a loop keeps (`inv`) |
| [ABCD](https://homes.cs.washington.edu/~bodik/ucb/research/pldi00.html), [Pentagons](https://microsoft.com/en-us/research/wp-content/uploads/2009/01/pentagons.pdf) | `a + k <= b` as a graph searched on demand; order beside intervals, which proved 83% of mscorlib's accesses | sums of two unknowns, which take the dearer octagons |
| [Ada](http://www.ada-auth.org/standards/12rm/html/RM-4-1-1.html) and SPARK | a length that belongs to the value; slices; §4's later step is a type predicate | an exception where a check fails; proof by a solver |
| [Rust](https://doc.rust-lang.org/std/primitive.slice.html) | two words; one kind that reads and one that writes; `let … else` | a panic on `v[i]`; lifetimes |
| [Zig](https://ziglang.org/documentation/master/) | `T?` | a check that depends on how it was built; `orelse` |
| [Cyclone](https://www.cs.cornell.edu/Projects/cyclone/online-manual/main-screen003.html), [Checked C](https://github.com/checkedc/checkedc-fork/wiki/Bounds-declarations) | plain pointers at the edge | a length that is another parameter; a check that stops the program |

## The review's 12 changes

All are taken. Two are done another way than it proposes (1 and 6).

| | Change | Here |
|---|---|---|
| 1 | a view has at most 2^47 bytes; `n <= size(v) / size(T)` | §1. **Not asked again at an export's entry:** its callers are modules whose checker kept the rule and whose interface hash agrees, and those that are not (`foreign`) pass no view. A compare there would be paid on every call for something already true |
| 2 | a `for`'s end taken once; facts dropped for what a body assigns | §2, forgetting |
| 3 | proved operations only, `0 <= i`, `a <= b`, exact `k`, a search that ends | §2 |
| 4 | no `fixed`, `fixed32`, `snorm16` from bytes | §1, `T031`, with `bool`, `ptr` and views |
| 5 | no forged views, none in state, no `stack` view that escapes | §1 and §3. The escape is caught at the call, so a function may keep what its caller may keep |
| 6 | `address(v)` on `&[T]` alone, or counted | **Counted.** Most foreign calls only read: `send`, a path, the extension names. They would all need a writable view of what they must not write |
| 7 | unaligned `load` and `store` apart from aligned `[T]` | §1 |
| 8 | typed `stack`, `&[T; n](v)`, `&v[i]`, `v[i].key = x`, `[u8](v)`, a writer, `pure` | §1, §3, §4 |
| 9 | no `[T; count]` from a parameter | gone; a local part does what `Reader.next` needed it for |
| 10 | no value after `else`; only on `let` and assignment; it leaves | §1 |
| 11 | no struct of views across an export | §3; `until` moves a cursor instead |
| 12 | `Release`, `accumulate`, `Pkm.check` mended; the measured programs committed | §4 and `measured/` |
