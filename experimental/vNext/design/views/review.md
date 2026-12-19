# Review of the views design (`design/views/README.md`)

Reviewed against `experimental/vNext/design/views/README.md` (at `def47f5251`), `spec/lang.md` (and §10 on `vnext-types`),
`spec/arithmetic.md` §3, `spec/abi.md`, `spec/layout.md`, `spec/pir.md`, `design/choice.md`, and the bootstrap compiler
(`bootstrap/Compiler/Front/*.cs`, `Lower/Lowering.cs`, `X64/Allocator.cs`). Five small probe programs were also compiled
with `puckc.dll` (Release) built from this worktree, and `dump_pir` printed the lowered PIR for the loop-break probe.
`README.md` was not modified.

## Verdict

The core direction—two-word views `[T]` / `&[T]`, compile-time difference-graph + interval proofs without a solver, and
explicit `else` instead of panics—fits Puck well. As written, however, the rules are **not ready to build**:

1. **Five soundness gaps** let accepted programs index out of bounds, forge arbitrary views from raw memory, construct
   forbidden `fixed`/`fixed32`/`snorm16` bit patterns, mutate read-only memory, or escape `stack` buffers.
2. **Several of the hand-checked proofs in `README.md` §1–§2 rely on unstated rules**; `Xxh3.accumulate` fails in four
   independent ways, including its own `else` parentheses rule and an unwrapped `n - from` (confirmed with `puckc check`).
3. **All three real-code rewrites hit a hard blocker** because there is no safe way to produce `&[[u8]]`, `&[ptr]`, or
   `&[StructWithView]` from `stack` or a caller's bump buffer. Once that gap is ignored, `gpu.puck`'s extension list needs
   **0%** redundant `else`s, `manifest` sits near **~11.5%**, and `plans.puck` hits **~37%** (>3.5× the 1-in-10 bar).
4. **The measured cost pairs in `README.md` §4 are not apples-to-apples** (`break` introduces a 3-branch `left` flag in
   `Lowering.cs`, confirmed in PIR), and **parameter-dependent `[T; count]` is not worth its complexity** (0 of 26
   `Reader.skip` calls in `src/` need it).

### Factual discrepancies noticed while checking

- The brief cites **2,412** raw `load`/`store` calls in `src/`. Counting non-comment `\b(load|store)\s*\(` matches across
  `experimental/vNext/src/**/*.puck` gives **2,487** (1,027 `gpu`, 306 `node`, 243 `os`, 16 `selector`, 243 `std`, 652
  `stub` of which 70 are `stub/win/os.puck` and 52 are `stub/linux/os.puck`, leaving **1,095** in non-OS `stub` +
  `selector` + `std` + `node`). `README.md`'s 2,487 and 1,095 match the source.
- `README.md` §2 is titled "Five pieces, today and as views" but presents **six** (`Http.content_range`, `Http.head`,
  `Pkm.check`, `Release`, `Xxh3.accumulate`, and `Reader`).

---

## 1. Soundness of the type rules

Ordered by severity. Each item names the gap, shows the shortest breaking program or step, and states the missing rule.

### S1. Byte-size overflow, unchecked `[u8; n](p)`, and `[T; n](v)` multiplication overflow

- **`size(v)` overflows `u64`.** `README.md` §1 caps `length(v)` (elements) at `2^47`, not `size(v)` (bytes).
  ```puck
  struct Big { b: [u8; 262144] }   // 2^18 bytes
  fn bad(v: [Big]) -> u64 {
    // length(v) = 2^47 satisfies the cap, but size(v) = 2^47 * 2^18 = 2^65 wraps to 0
    return size(v)
  }
  ```
  *Missing rule:* Cap `size(v) <= 2^47` (or `length(v) * stride(T) <= 2^47`), not just `length(v)`.
- **`[u8; n](p)` violates the `2^47` invariant and collides with `none`.** §1 says `[u8; n](p)` is the author's unchecked
  claim. If a caller passes `n = 0xFFFFFFFFFFFFFFFF` (or any `n > 2^47`), downstream code assumes `length(v) <= 2^47` so
  `i + 1` needs no `wrap`, and `[u8]?` uses length `−1` as `none`. A length of `−1` turns a live view into `none`, and
  `2^64 - 1` makes `i + 1` wrap to `0`.
  *Missing rule:* `[T; n](p)` (and `length(v)` at every FFI/export entry) must refuse or clamp `n > 2^47` (or
  `n * stride(T) > 2^47`) unless the caller proves it in range.
- **`[Pair; n](data)` multiplication overflow.** With a runtime `n: u64`:
  ```puck
  struct Pair { key: u32 value: u32 }   // 8 bytes
  export fn bad(data: [u8], n: u64) -> u32 {
    let pairs = [Pair; n](data) else { return 0 }  // n = 2^61 -> n * 8 == 0 <= size(data)
    return pairs[0].key                            // reads past a 0-byte view
  }
  ```
  *Missing rule:* Emit the check as `n <= size(data) / stride(T)` (or check `n <= 2^47` first) so the comparison cannot
  overflow `u64`.

### S2. Loop back-edge invalidation when `for` iterates over `length(v)` of a reassigned `var` view

In today's compiler, `Lowering.cs:403` snapshots `end` once before entering `for i in start..end`, while
`Checker.Statements.cs:376-382` calls `Havoc(body)` **before** inserting the counter's range facts:

```puck
export fn bad(data: [u8]) -> u8 {
  var v: [u8] = data
  var out: u8 = 0
  for i in 0..length(v) bound 100 {
    out = v[i]       // proved on iteration 0 and on iteration 1 if i + 1 <= length(v) survives!
    v = data[0..0]   // length(v) is now 0, while the loop's snapshotted end is still data's length
  }
  return out
}
```

If the view extension copies `For`'s pattern (`Havoc(body)` first, then add `i + 1 <= length(v)`), iteration 1 reads
`v[1]` from a zero-length view. Even when `v` is reassigned inside a nested loop, every fact referencing `length(v)` or
`size(v)` (both incoming `x + k <= length(v)` and outgoing `length(v) + k <= y`) must be dropped before entering the
loop body and on every assignment to `v` or to a local struct holding `v`.

*Empirical check (`probe_havoc.puck`, executed with `puckc check`):* Today's `Havoc` already walks nested loops
recursively (`t[n]` fails `R005`: `0 to 18446744073709551615`), while `t[i]` passes because `end` is snapshotted at
entry. So `For` must **never** record `i + 1 <= length(v)` if `v` appears anywhere in the loop body's assigned set;
alternatively, freeze the loop bound in an immutable hidden `let` or require `let` views for unguarded indexing.

### S3. Invalid bit patterns via byte-to-struct casts and raw-pointer view forgery

- **`fixed`, `fixed32`, and `snorm16` are excluded bit patterns.** `README.md` §1 allows bytes to become "structs of
  numbers, enums, sets and their arrays, never one that holds a `ptr`, a view or a `bool`." In `Types.cs` and
  `spec/arithmetic.md` §2, `fixed` and `fixed32` are numbers, yet raw `MIN` (`i64.MinValue` / `i32.MinValue`) is **not a
  value** (`FIX01`). Likewise `snorm16` forbids `-32768` (`LAY10`, `spec/layout.md` §8). Casting untrusted network bytes
  into `struct S { x: fixed }` produces `MIN`, breaking `abs`/`neg` totality and range proofs without triggering any
  diagnostic.
  *Missing rule:* Byte-to-struct casts may contain only total-bit-pattern types (`i8..i128`, `u8..u128`, `enum`, `set`,
  and arrays/structs of them)—not `bool`, `ptr`, views, `fixed`, `fixed32`, or `snorm16`. (A checked cast or `else`
  check is needed to construct `fixed`/`fixed32`/`snorm16` from bytes.)
- **`Struct(p)` forges arbitrary views.** `spec/lang.md` §6 allows `Struct(p)` over any `ptr`. If structs may hold views
  (`Cut`, `Cursor`), then `Cut(p).before` reads an unchecked `(ptr, length)` pair straight out of raw memory, bypassing
  `[u8; n](p)` and hiding unchecked view fabrication from the proposed §6 module audit law.
  *Missing rule:* Forbid `Struct(p)` (and `load`/`store` of structs) when the struct contains a view—or treat any such
  cast as an unchecked claim counted by the same law as `[u8; n](p)`.

### S4. Difference-graph unsoundness: `wrap`/`sat`, signed indices, mixed-sign casts, `a > b`, weight overflow

Without explicit restrictions on what feeds the `a + k <= b` graph, five short programs prove false bounds:

1. **`wrap` inside a condition:**
   ```puck
   export fn bad(v: [u8], a: u64) -> u8 {
     if wrap(a + 1) <= length(v) {   // holds for a = 2^64 - 1, where wrap(a + 1) == 0
       return v[a]                   // falsely proves a + 1 <= length(v) -> OOB at 2^64 - 1
     }
     return 0
   }
   ```
   *Rule:* Only `Mode.Proved` operations (never `wrap` or `sat`) may add edges to the difference graph.
2. **`sat` creating a contradictory edge (`1 <= 0`):**
   ```puck
   export fn bad(v: [u8], a: u64, b: u64) -> u8 {
     if sat(a + 1) <= b and b <= a { // holds when a = b = 2^64 - 1!
       // If treated as a + 1 <= b and b <= a, the graph has a positive cycle (1 <= 0)
       return v[999999]              // vacuously proved if cycle means unreachable
     }
     return 0
   }
   ```
   *Rule:* Reject `sat` from the graph, and make graph search cycle-safe (shortest-path / Bellman-Ford / visited-set DFS)
   so even genuinely unreachable branches like `if a < b and b < a` never infinite-loop the compiler.
3. **Signed indices and mixed-sign casts:**
   ```puck
   export fn bad_signed(v: [u8], x: i64) -> u8 {
     if x < length(v) { return v[x] }     // x = -1 passes signed x < len, indexes at -1
   }
   export fn bad_cast(v: [u8], x: i64) -> u8 {
     if x < 4 and length(v) >= 4 {
       return v[wrap(u64(x))]             // x = -1 becomes 2^64 - 1
     }
     return 0
   }
   ```
   *Empirical check (`probe_cast.puck`, executed with `puckc check`):* Today's compiler already refuses both
   `if x >= 0 { if u64(x) < 4 { return t[x] } }` (`R005`: `0 to 9223372036854775807`) and
   `if x < 4 { return t[wrap(u64(x))] }` (`R005`: `0 to 18446744073709551615`). In `Checker.Calls.cs:575`, a proved-in-range
   narrowing/sign conversion emits `ConvertOp.Wrap`, and `Refine` (`Checker.Expressions.cs:823`) only recurses through
   `ConvertOp.Convert`. The views checker must require `0 <= i` for every signed index/slice/count (`count: i32` in
   `[u8; count]`) and must never equate `wrap(u64(x))` with `x` unless `x >= 0`.
4. **Reversed slice bounds (`v[a..b]` with `a > b`):**
   If the rule checks only `b <= length(v)` and forgets `0 <= a <= b`, `v[8..3]` computes `length = 3 - 8 = 2^64 - 5`.
   *Rule:* Require all three: `0 <= a`, `a <= b`, and `b <= length(v)`.
5. **Edge-weight overflow:**
   Storing `k` in `long` lets `a + 2^62 <= b` and `b + 2^62 <= c` wrap `k`. *Rule:* Store weights in `BigInteger` (matching
   `Range` in `Types.cs`).

### S5. Escaping `stack` views, use-after-`host.release`, `address(v)` mutability, `foreign puck`, and threads

- **`stack` escapes four ways that "do not return one" misses:**
  1. Storing into an out-parameter struct: `fn leak(out: &Box) { out.view = stack(64) }`.
  2. Storing into a writable view of views: `fn leak(lines: &[[u8]]) { lines[0] = stack(64) }`.
  3. Writing `address(stack(64))` into a `cell` or calling a callee that stores it in one.
  4. Untracked multi-arg return: `fn pick(a: [u8], b: [u8], which: bool) -> [u8]`. A caller passing `pick(data, stack(64), false)` must be refused unless the checker tracks provenance per parameter (or refuses returning any view derived from a `stack` parameter unless proven disjoint).
- **`address(v)` strips read-only constness.** `README.md` §1 says `[u8]` "only reads", yet `address(v)` yields a plain
  `ptr`. Passing `address("literal")` or `address(ro_view)` to `store` or `Os.receive` mutates `.rodata` or a caller's
  immutable buffer, and breaks the read-only assumption behind `choice.md` 20.
  *Missing rule:* Either split `address(v)` (only on `&[T]`) from a read-only check, or document it as an unchecked
  escape counted by the §6 audit law.
- **`foreign puck` bypasses view checks.** `spec/lang.md` §5 lets the stub invoke mapped exports via `foreign puck` with
  raw scalar arguments and no interface hash verification. That's the stub's trust boundary, but `README.md` §3 should say
  so explicitly (and specify the `none` representation for `[u8; count]?` when `count == 0`—a 0-length view at `null` is
  indistinguishable from `none` if length is not returned separately as `−1` in `rdx`).
- **Views in shared memory and `state`.** `README.md` §1 never explicitly forbids views in `state` blocks (`T008` in
  `Checker.cs:448` checks only `Kind.Ptr`, not views). Two threads reading/writing a 16-byte `(ptr, length)` in a shared
  struct can tear address from length (as §6 notes). *Rule:* Refuse views in `state` (`T008`) and state that cross-thread
  memory never holds views.
- **Callee mutating a length via `&Cursor`.** Sound only if `MemoryRead` is never entered into `Flow` (not even across
  two reads of `r.rest` within one expression). `README.md` says "Memory is read each time, so take a view out of a struct
  by `let` first"; the checker must enforce that strictly, including disabling CSE across calls/stores.

### S6. Step-by-step audit of the hand-made proofs in `README.md` §1 and §2

| Example | Passes rules as written? | Missing rule or bug required to pass |
|---|---|---|
| `Fields.cut` (`§1`) | Needs 1 unstated rule | `text[i + 1..]` requires querying an arithmetic *expression* `i + 1` against the graph (from `for i in 0..length(text)` → `i + 1 <= length(text)`), not just named variables. |
| `Fields.sum` (`§1`) | Needs 4 unstated rules | (1) `load(T, v) else { <leaves> }` must teach `size(T) <= size(v)`; (2) `size([u8]) == length([u8])`; (3) `count: u32` widened implicitly as `[Pair; count]` count; (4) `Pair(data[4..])` is only 4-byte aligned, conflicting with `layout.md` §2 alignment if `Pair` holds `u64` (here `u32`, 4-aligned). |
| `digits` / `content_range` (`§2`) | Needs 3 unstated rules | (1) Anonymous graph node for `min(length(text), 19)` (`m <= length(text)` and `m <= 19`) so `text[n]` inside `while n < min(...)` proves; (2) `text[0..n] else { return none }` teaches `n <= length(text)` for `text[n..]`; (3) string literal `"bytes "` / `"-"` must coerce to `[u8]` instead of `ptr` (today `Checker.Expressions.cs:112` returns `SymbolAddress`). |
| `Http.head` (`§2`) | Needs 2 unstated rules | (1) `length(value) >= 2 and length(value) <= 66` must refine both the interval (so `length(value) - 2` passes `R001` and `for` needs no `bound`, `R009`) and the graph (so `i + 1 <= length(value) - 2` and `i + 2 <= length(value)` hold); (2) `to.tag[i] = value[i + 1]` needs an expression node linking `i` to `length(value) - 2`. |
| `Pkm.check` (`§2`) | Needs 3 unstated rules | (1) `let imports = [Import; Header(image).imports](tables) else { return 1 }` must teach `size(imports) <= size(tables)` for `tables[size(imports)..]`; (2) `size(tables) == length(tables)` bridge for `[u8]`; (3) `Header(image)` (and `Import`, `Export`) must allow unaligned reads over `[u8]` (see §5 below). |
| `Release` (`§2`) | **Fails as written** | In `src/stub/release.puck`, `n` is `u32`. With `n >= length(lines)` where `length(lines) <= 2^47`, `n = n + 1` fails `R001` unless `n` is `u64`! Also: `Exclude` (`!= 0`) must track `length(line.before)`; callers cannot allocate `&[[u8]]` from `stack` under §1's rules; and a post-loop `lines[0..n]` needs a redundant `else`. |
| `Xxh3.accumulate` (`§2`) | **Fails 4 ways** | (1) **`n - from` fails `R001`** unless `for` teaches `from <= n` and plain `-` queries the graph (settled below with `probe_sub_unwrapped.puck`). (2) `stripes[n - from].w else { break }` **violates §1's own parentheses rule** ("Inside a longer expression it stands in parentheses")—it must be `(stripes[n - from] else { break }).w`. (3) `let d = stripes[n - from].w` **violates `T011`** (`[u64; 8]` is an array, never a value; `.w` would have to yield a `[u64; 8]` view, and `Words(...)` would have to yield a place). (4) `Words(secret[n * 8 + (odd & 1)..])` needs interval lower-bound subtraction on `length(v[a..])` **and reads `u64` at odd byte offset `121`** (`15 * 8 + 1`). |
| `Reader` / `Inputs.read` (`§2`) | Needs 2 unstated rules | (1) `rest[0..count]` must teach `length(part) == count` and coerce `[u8]` → `[u8; count]`; (2) `load(u32, event[42..])` is unaligned (42 mod 4 = 2). |

*Empirical check for `Xxh3.accumulate` (`probe_sub_unwrapped.puck`, executed with `puckc check`):*
```text
probe_sub_unwrapped.puck:5:13: error R001: this difference lies from -18446744073709551615 to 15,
  and u64 holds 0 to 18446744073709551615; prove it smaller, or write wrap(...) or sat(...)
```
(Note: when `n - from` is wrapped in `wrap(s + (n - from))`, `probe_sub.puck` exits 0 only because `wrap(...)`
propagates `wrapping = true` down into `n - from` at `Checker.Calls.cs:197`. Inside `stripes[n - from]`, `Element` calls
`Unwrapped(...)` at `Checker.Expressions.cs:402`, so `n - from` is checked unwrapped and fails `R001`.)

---

## 2. Use: three real-code rewrites

### A. Stub's `manifest` line reader (`src/stub/release.puck`)

Rewritten against the proposed rules (omitting crypto checks and `channel_ok`/`order`, which work cleanly as `[u8]`):

```puck
// Hard blocker: callers cannot create &[ [u8] ] from stack() under §1.
export fn split(text: [u8], lines: &[[u8]]) -> [ [u8] ]? {  // return slice fails without lifetime/alias rules
  for i in 0..length(text) bound 4294967295 {
    let c = text[i]
    if c > 126 or (c < 32 and c != 10) { return none }
  }
  if length(text) == 0 or text[length(text) - 1] != 10 { return none }
  var n: u64 = 0                                   // must be u64, not u32, or n + 1 fails R001
  var rest = text
  while length(rest) > 0 bound 1048576 {
    let line = Bytes.cut(rest, 10) else { return none }
    if length(line.before) == 0 or line.before[length(line.before) - 1] == 32 { return none }
    if n >= length(lines) { return none }
    lines[n] = line.before
    n = n + 1
    rest = line.after
  }
  return lines[0..n] else { return none }          // REDUNDANT #1: loop havoc dropped n <= length(lines)
}

fn fields(line: [u8], out: &[[u8]; 8]) -> u64? {
  var n: u64 = 0
  var rest = line
  while true bound 9 {
    let cut = Bytes.cut(rest, 32) else {
      if n >= 8 { return none }
      out[n] = rest
      return n + 1
    }
    if n >= 8 { return none }
    out[n] = cut.before
    n = n + 1
    rest = cut.after
  }
  return none
}

// In manifest:
  let f = stack([u8], 8)                           // BLOCKER: stack() only makes [u8], not &[[u8]; 8]
  var at: u64 = 1
  // ... after role loops, inside the object duplicate check:
    for j in roles..at bound 1048576 {
      let prev_line = lines[j] else { return 1 }   // REDUNDANT #2: take proved at < length(lines), lost across call
      let k = fields(prev_line, &g) else { return 1 }
      if k == 4 and Bytes.equal(g[2], f[1]) { return 6 }
    }
  // Computing the signing input length (text[0..offset_of(signature_line)]):
  let sig_line = lines[at] else { return 1 }       // already checked by take
  let off = u64(address(sig_line)) - u64(address(text))  // raw pointers: views lost their offset from text!
  let signed = text[0..off] else { return 1 }      // REDUNDANT #3: cannot prove sig_line lies inside text
```

- **Hard blocker:** Cannot create `&[[u8]]` or `&[[u8]; 8]` from `stack(...)` (nor return `lines[0..n]` cleanly without
  aliasing rules).
- **Redundant `else`s:** ~3 across ~26 accesses (**~11.5%**), right past the 1-in-10 threshold. Worse, computing the
  signing-input prefix drops back to `address(...)` subtraction because views do not carry their parent offset (and
  `length(text) - length(rest)` loses `length(rest) <= length(text)` across loop havoc).

### B. `src/node/plans.puck`'s plan index

```puck
struct Plan {
  from: [u8]
  next: &[u8]          // BLOCKER: bump buffer cannot yield &[Code], &[Block], &[Step], &[Seat], &[Port]
  code: &[Code]        // BLOCKER: Code, Block, Step, Seat, Port hold views/ptrs; §1 forbids carving them
  block: &[Block]
  step: &[Step]
  seat: &[Seat]
  port: &[Port]
  order: [u32]         // or &[u8] of validated 4-byte records
  prev: [Prev]
  field: [FieldCopy]
  frame: [u8]
  budget: [u8]
  pool: [u8]
  // ...
}

// Every single accessor needs a restatement AND a redundant else (13 accessors + dress):
export fn layout_of(p: &Plan, i: u32) -> [u8] {
  let blocks = p.block                             // restatement (memory read each time)
  let b = blocks[i] else { return "" }             // REDUNDANT: caller validated i < blocks
  return b.layout
}

// In ordered() pass 2, after pass 1 already proved every order[i] in 1..blocks-1:
  for i in 0..length(steps) bound 1048576 {
    let idx = load(u32, order[u64(i) * 4..]) else { return 1007 }  // REDUNDANT: checked in pass 1
    let blocks = p.block                                           // restatement
    let b = blocks[idx] else { return 1007 }                       // REDUNDANT: checked in pass 1
    // ...
    b.pending = 0                                  // UNSPECIFIED: does &[Block] allow b.pending = 0 via &b?
  }

// In digests(): section ranges were already validated against p.from in open():
  let from = p.from                                // restatement
  let s0 = from[32..32 + u64(p.sections[0])] else { return }       // REDUNDANT
  let s1 = from[32 + s0_len..32 + s0_len + s1_len] else { return } // REDUNDANT
```

- **Hard blocker:** `more` (`plans.puck:46`) carves typed records (`Code`, `Block`, `Step`, `Seat`, `Port`) out of one
  caller-supplied `kit` buffer. Every one of those structs holds views or pointers, which §1 forbids constructing from
  bytes. Additionally, §1 does not specify `&v[i]` or `v[i].field = x` for `&[Struct]`.
- **Redundant `else`s & restatements:** Across ~65 indexed/sliced accesses (`plans.puck` has 13 accessors + `dress`,
  `ordered` pass 2, `repeated`, `bind`, `wire`, `digests`, `previous`, `show`, `migration_of`), **~24 (~37%)** need a
  redundant `else` or unreachable `if` guard because cross-pass and cross-function invariants (`p.steps + 1 == p.blocks`,
  `order[i] < p.blocks`, `sections[0..3]` sum inside `p.from`) live in struct fields that `Flow` cannot track. That is
  **>3.5× the 1-in-10 bar**. It also forces ~15 `let x = p.y` restatements.

### C. `src/gpu/gpu.puck`'s extension list

```puck
struct ExtensionProp { name: [u8; 256] spec_version: u32 }

fn same_cstr(a: [u8], b: [u8]) -> bool {
  for i in 0..min(length(a), 256) bound 256 {
    let x = a[i]
    let y = b[i] else { return x == 0 }
    if x != y { return false }
    if x == 0 { return true }
  }
  return true
}

fn listed(props: [ExtensionProp], name: [u8]) -> bool {
  for i in 0..length(props) bound 512 {
    if same_cstr(props[i].name, name) { return true }   // needs .name -> [u8] view, not array copy
  }
  return false
}

// In make_device():
  var k: u64 = 1
  names[0] = "VK_KHR_swapchain"                    // BLOCKER: stack() cannot make &[ptr; 8] for Vulkan
  if (feats & 1) != 0 {
    names[k] = "VK_KHR_present_id2"                // proved: k in [1, 1]
    names[k + 1] = "VK_KHR_present_wait2"          // proved: k + 1 in [2, 2]
    k = k + 2
  }
  if (feats & 2) != 0 { names[k] = "VK_EXT_swapchain_maintenance1"; k = k + 1 }
  if (feats & 4) != 0 { names[k] = "VK_KHR_pipeline_executable_properties"; k = k + 1 }
  if (feats & 16) != 0 {
    names[k] = "VK_EXT_present_timing"; k = k + 1
    if listed(props[0..n], "VK_KHR_calibrated_timestamps") {
      names[k] = "VK_KHR_calibrated_timestamps"; k = k + 1
    }
  }
```

- **Hard blocker:** `props` (`stack(131072)`) must become writable `&[ExtensionProp; 500]`, and `names` must be
  `&[ptr; 8]` (since `vkCreateDevice` reads `char** ppEnabledExtensionNames`), neither of which §1 supports.
- **Redundant `else`s:** **0 / ~11 accesses (0%)** once typed stack views exist.
- *Empirical check (`probe_gpu_k.puck`, executed with `puckc check`):* **EXIT=0.** Today's `Flow` interval tracker already
  proves all 7 `names[k]` writes across the 4 `if` blocks without any extra checks.

### Use summary

| Real-code piece | Hard blocker | Redundant `else` / guards | Rate |
|---|---|---|---|
| `release.puck` (`manifest`) | No `&[[u8]]` / `&[[u8]; 8]` from `stack` | ~3 / ~26 | **~11.5%** |
| `plans.puck` (plan index) | No carving `&[StructWithView]` from bump buffer; no `&v[i]` | ~24 / ~65 (+ ~15 `let` restatements) | **~37%** |
| `gpu.puck` (extension list) | No typed `&[ExtensionProp]` / `&[ptr; 8]` from `stack` | 0 / ~11 | **0%** |

Single-pass parsers stay clean; multi-pass indexed tables break the 1-in-10 target badly without either invariant
annotations or a clean pattern of keeping verified slices in local variables / unchecked internal indices inside a module.

---

## 3. Answers to the three questions in `README.md`

### Q1. Can a chain of facts prove something false across `wrap`, signed→unsigned, or an inner-loop `var`?

**Yes to all three** unless the checker adds explicit rules:

1. **Across `wrap`:** `if wrap(a + 1) <= length(v) { return v[a] }` succeeds for `a = 2^64 - 1` if `wrap(a + 1)` emits
   `a + 1 <= length(v)`. Same for `sat(a + 1) <= b and b <= a` (contradictory cycle `1 <= 0`). *Fix:* Only `Mode.Proved`
   operations feed the difference graph.
2. **Signed→unsigned:** `if x < length(v) { return v[x] }` for `x: i64 = -1`, and `wrap(u64(x))` after `x < 4`, both
   falsely admit negative values. *Fix:* Require `0 <= i` on every signed index/slice/count; never refine through
   `ConvertOp.Wrap` unless the source range is already non-negative. (`probe_cast.puck` confirmed today's checker refuses
   both because `Checker.Calls.cs:575` emits `ConvertOp.Wrap` and `Refine` ignores it.)
3. **Inner-loop `var`:** `var v = data; for i in 0..length(v) bound 100 { ...; for j in 0..1 { v = data[0..0] } }`
   lets `i + 1 <= length(v)` stay valid across a back edge even though `v` shrank to 0. *Fix:* Drop both incoming and
   outgoing edges for any variable assigned anywhere inside a loop (including nested loops—`Havoc` already walks
   recursively, confirmed by `probe_havoc.puck`) **before** recording `for` counter facts about `length(v)`.

### Q2. Does an access's `else` read wrongly beside the `else` of `if` and `match` (§10)?

**Yes.** It collides both grammatically and visually:

- In `if cond then a[i] else b` (`Parser.cs:872`), `else` already binds the conditional expression.
- In `if check(v) else { return false } { body }`, two braced blocks sit back to back after `else`.
- In `match f() else { return 0 } { ok { ... } else { ... } }`, `else` means two different things on one line.
- Even `README.md` §2 broke its own parentheses rule in `Xxh3.accumulate` (`stripes[n - from].w else { break }`).

Notably, **0 of the 17 `else` uses in `README.md` use value fallback** (`else <value>`); every single one diverges
(`return`, `break`). *Recommendation:* Restrict `else { diverge }` to `let`/`=` statement right-hand sides (like Rust's
`let ... else`), or spell expression-level fallback `orelse` (like Zig) and drop value-fallback `else <value>` from v1.

### Q3. Is `[u8; count]` worth its place?

**Split it:** **keep** constant-length `[T; N]` (`[u8; 32]`, `&[u8; 4]`); **cut** parameter-dependent `[T; count]`.

Census of all **26** `Reader.skip(...)` calls across `experimental/vNext/src/**/*.puck`:

| Kind | Count | Where |
|---|---|---|
| Constant length | 15 | `inputs.puck` (4: 32, 32, 40, 32), `migrations.puck` (2: 3, 12), `plans.puck` (9: 32×6, 64, 16, 32) |
| Count × fixed stride | 7 | `plans.puck` (`slots*8`, `reads*4`, `writes*4`, `steps*4`, `prevs*12`, `fields*12`, `frames*36`) |
| Dynamic raw byte payload | 4 | `inputs.puck` (`command`, `sample`, `event`), `layouts.puck` (`image`) |
| Needs dynamic `[u8; count]` for field reads | **0** | (Even `Inputs.read`'s 46-byte event header in `README.md` §2 is a constant `[u8; 46]`.) |

Parameter-dependent `[T; count]` introduces dependent types, complicates interface hashes and ABI lowering, and creates
the `count == 0` / `none` ambiguity—all to save zero real sites in `src/`.

---

## 4. Cost

- **The measured pairs in `README.md` §4 are not alike.**
  - **`Http.head` (1,563–1,569 vs 1,860–1,868 ns, +19%):** Mixes extra cross-module `Bytes.cut` calls, `trimmed`, and
    `left`-flag lowering from `break`/`return`. The benchmark prototype is not committed in the worktree, so it cannot be
    re-run or isolated here.
  - **`Xxh3.hash` (583–586 vs 696 / 667–669 ns, +19% / +14%):** Compares a `break`-free loop against a loop with
    `break`. And even the hand-written assembly in §4 keeps a second exit branch (`cmp rsi, rdx; jae done`) because
    `n - from < length(stripes)` involves three variables (`n`, `from`, `length(stripes)`), which `a + k <= b` cannot prove.
- **What a failed loop proof actually costs (`probe_break_pir.puck`, executed via `dump_pir`):**
  Comparing two 16-trip loops in today's compiler shows the exact lowering penalty for a single `break`:
  - **`@no_break`:** One carried variable (`%s: u64`), zero conditionals inside the loop, `next %t.4`.
  - **`@with_break`:** Adds `%left: u32 = 0` to `carry(...)`, emits `if %t.2 -> (u32) { yield 2 } else { yield 0 }`, wraps
    the rest of the body in `%here = eq %left.2, 0; %s.2 = if %here -> (u64) { ... } else { yield %s }`, and emits
    `%stays = lt %left.2, 2; next %left.2, %s.2 while %stays`.

  So today, every failed proof that falls back to `else { break }` triggers `NeedsFlag` (`Lowering.cs:256`) and pays three
  extra conditionals per iteration. Even after direct-jump loop lowering, a failed proof adds 1–2 branches per turn,
  blocks vectorization, and for writes forces an explicit `if` guard.
- **Cost of `T?` to callers:**
  - `[T]?` fits in `rax, rdx` (`length = -1` for `none`).
  - Scalar `T?` (`u32?`) takes two registers (`rax, rdx`), and `Cut?` (4 words) spills extra return slots onto the
    caller's stack (`spec/abi.md` §1).
  - `Allocator.cs:18` has only **5 callee-saved GPRs** (`rbx r12 r13 r14 r15`). Three live two-word views across a call
    consume 6 GPRs and immediately spill to the frame.
  - Because `T?` cannot be stored in a `var` or returned without unwrapping, callers cannot defer error handling or
    compose pipelines without `else` at every call site.

---

## 5. What is missing

1. **Views of structs, words, `ptr`, and vectors.**
   - Writable typed stack allocation (`stack(T, N)` -> `&[T; N]`) and typed slice reinterpretation (`&[T; n](buf)`) are
     required by all three real-code rewrites (`release.puck`, `plans.puck`, `gpu.puck`).
   - Element mutation and sub-borrowing (`v[i].field = x`, `&v[i]`) on `&[Struct]` are not specified.
   - Converting `[T]` → `[u8]` (for padding-free types) is absent, yet hashing (`Sha256.update`, `Xxh3.hash`) needs it.
   - Effect inference is unspecified: read-only `[T]` operations should be `pure` (or explicitly documented as `node`),
     or `sim`/pure helpers cannot use `Bytes.cut`.
2. **Alignment and byte order.**
   - `README.md` §2 silently reads unaligned structs/words (`Words(secret[121..])`, `load(u32, event[42..])`,
     `Header(image)` / `Import` over `[u8]`), contradicting `spec/layout.md` §2, `spec/pir.md` §3.4, and strict-alignment
     ISA 2 (AArch64).
   - State explicitly: `load(T, bytes)` is unaligned little-endian (`bswap` for big-endian); `[T]`/`&[T]` are aligned to
     `align(T)` (so `[T; n](bytes)` checks alignment or fails to `else`); atomics and `&T` are forbidden on unaligned
     views.
3. **Writing.**
   - `store(T, &[u8], x)`, `&T(buf)`, slicing `&[T][a..b]` staying writable, and a `Writer` cursor are missing. Notably,
     `README.md`'s own motivating bug—`Http.put` overrunning a 256-byte buffer in `puck head`—is **never rewritten** in
     `README.md`!
4. **Views in structs and `state`.**
   - Forbid views in `state` (`T008`). Allow arrays in `&State` to yield `&[T; N]`.
   - Forbid `Struct(p)` on structs holding views (S3).
   - Decide whether `&[T]` may live inside a struct (needed for `Plan`, complicates `choice.md` 20 overlap checking).
5. **GPU path.**
   - CPU `gpu.puck` handles Vulkan setup; shader-side storage buffers in SPIR-V 1.6 `Logical` addressing have no 64-bit
     `ptr`, use `u32` `OpArrayLength`, and cannot slice or store views in structs. Document `[T]`/`&[T]` as CPU-only in v1
     while keeping the syntax and proof rules compatible with future shader buffers.

---

## 6. What is too much for v1

- **Parameter-dependent `[T; count]`** (see Q3: 0 of 26 `Reader.skip` calls need it; constant `[T; N]` suffices).
- **Expression-level value-fallback `else <value>`** (0 of 17 uses in `README.md`; conflicts with `if ... then ... else`).
- **Multi-slot export returns (`Cut?`)** changing `spec/abi.md` §1 and §4. Returning `[T]?` and scalar `T?` already fits
  in `rax, rdx`; multi-word optional struct returns can stay module-internal until needed.

---

## 7. Comparison with Wuffs, SPARK, Rust, and Checked C

| Aspect | Puck views (`README.md`) | [Wuffs](https://github.com/google/wuffs/blob/main/doc/note/facts.md) | [SPARK (Ada)](https://docs.adacore.com/spark2014-docs/html/ug/en/source/how_to_write_loop_invariants.html) | [Rust](https://doc.rust-lang.org/std/primitive.slice.html) | [Checked C](https://github.com/checkedc/checkedc) |
|---|---|---|---|---|---|
| Bounds proof model | Interval + difference graph `a + k <= b`, fallback to `else` | Compile-time [bounds & overflow](https://github.com/google/wuffs/blob/main/doc/note/bounds-checking.md) from types + named facts; no solver | SMT provers (CVC5/Z3) + `Loop_Invariant` | Runtime panic on `v[i]`; `get()` returns `Option` | Static checks + runtime traps on `_Array_ptr` |
| Missing proof | Explicit `else` (branch) | Compile error (no hidden check) | Unproved VC error | Silent panic unless using `.get()` | Runtime abort |
| Representation | Two words (`ptr`, `len`) | Two words ([`slice`](https://github.com/google/wuffs/blob/main/doc/note/slices-arrays-and-tables.md)) | Unconstrained array + bounds descriptor | Two words (`*const T`, `usize`) | Pointer + separate [`count(n)` / `bounds(l, h)`](https://github.com/checkedc/checkedc-fork/wiki/Bounds-declarations) |
| Loop facts | `Havoc` drops assigned vars; no `inv` | Explicit `inv` facts on loops | Explicit `pragma Loop_Invariant` (auto-unrolls small `for` loops) | None (runtime checks / iterators) | Flow-sensitive + `_Bundled` blocks |
| Aliasing / lifetime | Overlap unchecked (`choice.md` 20); `stack` return banned | Single-direction [`io_buffer`](https://github.com/google/wuffs/blob/main/doc/note/io-input-output.md) | [Anti-aliasing §6.4.2](https://docs.adacore.com/spark2014-docs/html/lrm/subprograms.html#anti-aliasing) + [access ownership §3.10](https://docs.adacore.com/spark2014-docs/html/lrm/declarations-and-types.html#access-types) | Borrow checker (`&[T]` / `&mut [T]`, [aliasing](https://doc.rust-lang.org/nomicon/aliasing.html)) | Checked scopes & [bounds-safe interfaces](https://github.com/checkedc/checkedc-fork/wiki/Interoperation-with-existing-C-code) |
| Byte reinterpretation / alignment | Unspecified (examples unaligned, allow `fixed`) | Explicit `peek_u32le` helpers | Representation clauses / unchecked conversion | [`align_to`](https://doc.rust-lang.org/std/primitive.slice.html) + `from_le_bytes`; [`transmute`](https://doc.rust-lang.org/nomicon/transmutes.html) is `unsafe` | Casts restricted in checked scopes |
| Slices | `v[a..b]` (must check `a <= b <= len`) | `x[i .. j]` proves `0 <= i <= j <= len` | [Slices §4.1.2](https://docs.adacore.com/spark2014-docs/html/lrm/names-and-expressions.html#slices) | `split_at` / `split_at_mut` | Sub-pointer with `bounds(lo, hi)` |

---

## 8. What to change in the design (fewest words)

1. Cap **`size(v) <= 2^47`** (not just `length(v)`), enforce it at `[T; n](p)` and export entry, and check **`n <= size(v) / stride(T)`** in `[T; n](v)`.
2. Snapshot `for` bounds or drop `i + 1 <= length(v)` whenever `v` (or a struct holding it) is assigned anywhere in the loop (including nested loops).
3. Feed the difference graph from **`Mode.Proved` operations only** (never `wrap` or `sat`), require **`0 <= i`** on signed indices/slices/counts, check **`a <= b <= length(v)`** on slices, store edge weights in **`BigInteger`**, and make graph search **cycle-safe**.
4. Forbid **`fixed`, `fixed32`, and `snorm16`** in byte-to-struct casts (only total-bit-pattern types).
5. Forbid **`Struct(p)`** on structs containing views, forbid **views in `state`** (`T008`), and ban `stack`-derived views from escaping via out-params, `&[[u8]]`, `cell`s, or multi-arg returns.
6. Restrict **`address(v)`** to `&[T]` (or classify `[u8]` → `ptr` as an unchecked escape counted by the §6 audit law).
7. Separate **unaligned little-endian `load(T, bytes)` / `store(T, &bytes, x)`** from **aligned `[T]` / `&[T]`** (and explicitly forbid atomics/`&T` on unaligned views).
8. Add **typed `stack(T, N)`**, writable **`&[T; n](buf)`**, **`&v[i]` / `v[i].field = x`**, padding-free **`[T]` → `[u8]`**, a **`Writer` cursor** (rewrite the motivating `Http.put` bug), and declare read-only `[T]` ops **`pure`**.
9. **Cut parameter-dependent `[T; count]`** (keep constant `[T; N]`).
10. **Drop value-fallback `else <value>`**; restrict `else { diverge }` to `let`/`=` statements (or spell expression fallback `orelse`).
11. **Defer multi-slot export returns (`Cut?`)** from v1 until `[T]?` and scalar `T?` prove insufficient.
12. Fix `Release` (`n: u64`), `Xxh3.accumulate` (`(stripes[n - from] else { break }).w`, `for` `from <= n` fact, `.w` as view, unaligned `secret[121..]`), `Pkm.check` (alignment), and commit the §4 benchmark programs so the timings are reproducible.
