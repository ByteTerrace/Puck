# Primitives and compiler obstacles

**This page ends when** the unbuilt physics primitives below are built or dropped, the remaining unverified guards in `src/` are audited, and each compiler obstacle below is either resolved in `bootstrap/Compiler/` or accepted in `spec/lang.md`.

## Open primitives

| Area | Open work |
|---|---|
| Closest points (piece 1) | `Segments.inside_cylinder` (capsule core inside a cylinder). `Boxes.shortest_exit` and `Segments.shortest_exit_from_box` exist; rim chamfers remain intentionally omitted. |
| GJK and EPA (piece 4) | Add oracle `property` checks to `Contacts.gap` against `Boxes.closest_point` and `Segments.closest_to_box`; verify `on_a` and `on_b` lie on their solids; add targeted cases for coplanar tetrahedron and origin-on-face; write fast versions of `Powers` (table and polynomial) and `Contacts` after hardware timing. |
| Unbuilt pieces (5–8) | 15-axis box-box test; inertia (symmetric 3×3 inverse, parallel axis, gyroscopic step); sequential impulses with union-find islands; XPBD nets. |
| Unverified guards in `src/` | 47 remaining `wrap`/`sat`/`max(..., 1)` guards check without the guard but change emitted code (list and tools in `design/clock/guards` on branch `steam-clock-zen4`). |
| Pending `std` cleanup | Narrow `Boxes.Span` (`src/std/boxes.puck`) to `unit64 in 0..=1` and remove the two `clamp` workarounds in `src/std/sweeps.puck` (struct member ranges already work). |

## Open compiler obstacles

Each item still reproduces against `bootstrap/Compiler/` (verified statically; live `puckc check` execution was skipped while the sandbox denies reading `NuGet.Config`).

1. **Two-term inequalities (`R001` / `R015`).** `Facts.cs` tracks only difference constraints `a + k <= b`, not `r + r >= b` (`Integers.nearest_divide`) or `s + ahead >= whole` (`Sweeps.sweep`).

   ```puck
   fn f(a: i32, b: i32 in 1..) -> i32 {
     let q = a / b
     let r = abs(a % b)
     if r < b - r or r == b - r { return q }
     return if a < 0 then q - 1 else q + 1  // R001
   }
   ```

2. **Cross-line implications (`R002`).** `Flow` does not carry `s_top != 0 => det > 0` across statements (`Segments.closest_points`).

   ```puck
   fn f(det: i64 in 0..=10, a: i64 in 0..=10) -> i64 {
     let s = if det > 0 then a else 0
     if s == 0 { return 0 }
     return s / det  // R002
   }
   ```

3. **Negated `and` on early return (`R001`).** `Checker.Expressions.cs` `Narrow` ignores `and` on the false branch (`Segments.rising`).

   ```puck
   fn f(a: i64, b: i64) -> u64 {
     if a >= 0 and b <= 0 { return 1 }
     if a > 0 { return u64(b) }  // R001
     return 0
   }
   ```

4. **Input-dependent return ranges (`R001`).** `Checker.cs` `Ended` tracks only a single symbolic upper bound against a parameter, so `Integers.floor_divide` returns full `T`, `Segments` keeps `sat` around `Integers.nearest_divide`, and returned struct members cannot express call-site bounds (`Segments.beyond_root`).

   ```puck
   struct Wide { high: u128 low: u128 }
   fn sq(a: u128) -> Wide { return Wide(high = a >> 64, low = a) }
   fn f(s: u128 in 0..=10, a: u128 in 0..=100) -> u128 {
     let w = sq(a = a)
     return s * w.high  // R001
   }
   ```

5. **Tuple/vector packing joins lane ranges (`R002`).** `Flow.Of` tracks no per-lane range (`spec/lang.md`).

   ```puck
   struct Share { p: i64 in 0..=10 q: i64 in 1..=10 }
   fn f(at: Share) -> i64 {
     let (p, q) = (at.p, at.q)
     return p / q  // R002
   }
   ```

6. **Fixed-point `all(abs(q) <= c)` not narrowed (`R015`).** `Formula.NarrowExact` handles `abs(x - y)` only, not `abs(q)`.

   ```puck
   fn use_small(p: fixed64x3 in -10..=10) -> bool { return true }
   fn f(p: fixed64x3) -> fixed64x3 { return p }
   every(p: fixed64x3) {
     let q = f(p = p)
     all(abs(q) <= 10)
     use_small(p = q)  // R015
   }
   ```

7. **`(low + high) / 2` midpoint bound (`R005`).** `Checker.Expressions.cs` `Midway` proves `low + (high - low) / 2`, not `(low + high) / 2` (`Crowds`).

   ```puck
   fn mid(a: [u64], from: u64 in 0..=100, to: u64 in 0..=100) -> u64 {
     if from < to and to <= length(a) {
       let m = (from + to) / 2
       return a[m]  // R005
     }
     return 0
   }
   ```

8. **Bitwise `|` widens disjoint shifted fields (`R015`).** `Types.cs` bounds `a | b` by `2^k - 1` where `+` is exact (`BroadPhase.cell_key`).

   ```puck
   fn pack(y: u64 in 0..=3, z: u64 in 0..=3) -> u64 in 0..=(3 << 4) + 3 {
     return (y << 4) | z  // R015
   }
   ```

9. **Bitwise loop accumulators and bit-length shifts (`R015`).** `Checker.Loops.cs` `Steps` tracks only additive/subtractive accumulators (`Powers.log2`), and `Types.cs` cannot correlate `v >> down` with `Bits.bit_length(v)` (`Contacts.scaled`).

   ```puck
   fn f() -> u64 in 0..1 << 8 {
     var bits: u64 = 0
     for i: u64 in 0..8 { bits = bits | (u64(1) << i) }
     return bits  // R015
   }
   ```

10. **No lane-wise reducer or lane index (`N010`).** `Boxes.shortest_exit` stays on `Box(3)` alone because `N = 2` rejects `.z`.

    ```puck
    fn least(v: fixed64xN) -> fixed64 where N in 2..=3 {
      return if N == 2 then min(v.x, v.y) else min(v.x, v.y, v.z)  // N010
    }
    ```

11. **Optional call cannot be compared with `none` (`T032`).** Only stored optionals compare with `none` (`spec/lang.md`).

    ```puck
    fn maybe(x: i32) -> i32? { return if x > 0 then x else none }
    example { maybe(x = 0) == none }  // T032
    ```

12. **One `property` and one `example` per function (`X001`).** `Checker.Statements.cs` rejects a second `property` or `example` (`BroadPhase.pairs`, `Powers.pow`).

    ```puck
    fn id(x: i32) -> i32 { return x }
    every(x: i32) { id(x = x) == x }
    every(x: i32 in 0..=10) { id(x = x) >= 0 }  // X001
    ```

13. **`property` input generation gaps (`X003` / syntax).** `property` accepts no `where` clause on generic `T`, rejects payload enums (`Contacts.gap`, `Supports.support`), and above 65,536 inputs uses a fixed 400 draws (`Products/Trials.cs`) with no way to request more cases or axis-aligned zero-lane vectors.

    ```puck
    enum Shape { point box(fixed64) }
    fn f(s: Shape) -> bool { return true }
    every(s: Shape) { f(s = s) }  // X003
    ```

14. **Constant table caching and scatter builders (`T016` / `A004`).** `ModuleSymbol.Answers` is in-memory only and not stored in the build cache (`Products/Shelf.cs`), so editing another function in the same module rebuilds large tables. Constants allow only literal lists or index comprehensions, not scatter-filled arrays (magic bitboard tables).

    ```puck
    fn fill(out: &[u32; 4]) { for i in 0..4 { out[3 - i] = i } }
    const t: [u32; 4] = fill()  // T016 / A004
    ```

15. **Formatter breaks long return range before parameters.** `src/compiler/form.puck` does not wrap the signature header in one outer group.

    ```puck
    const n = 100
    fn f(aaaaaaaaaaaaaaaaaaaaaaa: i64 in -n..=n, bbbbbbbbbbbbbbbbbbbbbbb: i64 in -n..=n) -> i64 in -2 * n..=2 * n {
      return aaaaaaaaaaaaaaaaaaaaaaa
    }
    ```
