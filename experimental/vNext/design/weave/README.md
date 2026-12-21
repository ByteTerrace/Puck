# Weaving and remaining obstacles

**This page ends when** `match` lowers to jump tables (for the Game Boy CPU workload) and each remaining compiler or tooling obstacle below is either resolved in `bootstrap/Compiler/` or accepted in `spec/lang.md`.

## Open

Each item still reproduces against `bootstrap/Compiler/` (verified statically; live `puckc check` execution was skipped while the sandbox denies reading `NuGet.Config`). Obstacles already listed in [`../primitives/README.md`](../primitives/README.md) are not repeated here.

1. **`let n = length(v)` loses the view-length loop bound (`R009`).** `Checker.cs` `IsLength` matches syntax `length(...)` only (`Neighborhoods.rebuild`).

   ```puck
   fn f(v: [u32]) -> u64 {
     let n = length(v)
     var s: u64 = 0
     for i in 0..n { s = wrap(s + i) }  // R009
     return s
   }
   ```

2. **A `var` set from a loop counter forgets `start <= k` (`R001`).** `Checker.Statements.cs` `Havoc` drops that relation (`Neighborhoods.rebuild`).

   ```puck
   fn f(n: u32 in 0..100) -> u32 {
     var start: u32 = 0
     for k in 0..n {
       let d = k - start  // R001
       start = k
     }
     return start
   }
   ```

3. **`isqrt` lacks relational bounds (`R001` / `R015`).** `Checker.Calls.cs` returns only the interval range, not `r * r <= s` or `r >= lane` (`Flocks`).

   ```puck
   fn f(x: u64 in 1..=1000, y: u64 in 0..=1000) -> u64 in 0..=1 {
     let s = u128(x) * u128(x) + u128(y) * u128(y)
     let r = isqrt(s)
     let rem = s - r * r          // R001
     return u64(u128(x) / r)      // R015
   }
   ```

4. **`lzcnt` landing shift loses correlation (`R015`).** `Types.cs` shifts independent interval corners (`Flocks.landed`).

   ```puck
   fn f(x: u64 in 1..=1 << 45, m: u64 in 1..=1 << 45) -> u64 in 0..1 << 46 {
     if x > m { return 0 }
     let up = lzcnt(m) - 18
     return x << up  // R015
   }
   ```

5. **Accumulators inside a `var` struct do not count (`R001`).** `Checker.Loops.cs` `Steps` tracks only plain local names (`Flocks.Mean`).

   ```puck
   struct Acc { x: i64 }
   fn f() -> i64 {
     var a = Acc(x = 0)
     for i in 0..10 { a.x = a.x + 1 }  // R001
     return a.x
   }
   ```

6. **`example` step limit is fixed at 10,000,000.** `Products/Trials.cs` has no per-example bound override (`Flocks` splits stress hashes across three functions).

7. **Struct and vector `const` tables cannot slice as views (`T011`).** Scalar tables support `t[..]`, but column-split struct and vector tables return `null` in `ResolveTable` (`Neighborhoods`, `Flocks`).

   ```puck
   struct P { x: u32 y: u32 }
   const pts: [P; 2] = [P(x = 1, y = 2), P(x = 3, y = 4)]
   fn count(v: [P]) -> u64 { return length(v) }
   fn f() -> u64 { return count(v = pts[..]) }  // T011
   ```

8. **`const` evaluation rejects `stack(Struct)` (`A004`).** `Checker.Views.cs` marks `stack` with `Node(...)` (`Flocks.swirl`).

   ```puck
   struct Rng { s: u64 }
   fn bump(r: &Rng) -> u64 {
     r.s = wrap(r.s + 1)
     return r.s
   }
   fn make(k: u32) -> u64 {
     let r = stack(Rng)
     return bump(r = &r)
   }
   const vals: [u64; 2] = [for k in 0..2 { make(k = k) }]  // A004
   ```

9. **Workspace structs holding views cannot run in simulation (`E002` / `T017` / `T026`).** `Flocks.step` still passes 20 parameters.

   ```puck
   export struct Work { a: &[u32] }
   export fn use(w: &Work) -> u64 { return length(w.a) }
   tick {
     let buf = stack([u32; 4])
     let w = stack(Work)  // E002
     w.a = buf
     let _ = use(w = &w)
   }
   ```

10. **Forwarding a `&T` parameter requires `&d` (`T001`).** Reading `d: &Draws` dereferences to `Draws` (`Flocks`).

    ```puck
    struct Draws { state: u64 }
    fn a(d: &Draws) -> u64 { return d.state }
    fn b(d: &Draws) -> u64 { return a(d = d) }  // T001
    ```

11. **Shift counts must match the operand's exact integer type (`T001`).** `Checker.Expressions.cs` requires `ta.Element == tb.Element`.

    ```puck
    fn f(x: i64, up: u64 in 0..64) -> i128 {
      return i128(x) << up  // T001
    }
    ```

12. **`puckc check` and `front/examples` (`Session { Scattered = true }`) disagree (`R001` / `A004`).** `Refine` and `IsConstant`/`Folded` do not unwrap `Sequence` nodes (`Neighborhoods`).

    ```puck
    struct Near { index: u32 squared: u64 }
    fn f(kept: &[Near], written: u32) -> u32 {
      return if u64(written) < length(kept) then written + 1 else written  // R001 under Scattered
    }
    ```

    ```puck
    struct P { x: u32 }
    fn make(i: u32 in 0..4) -> P { return P(x = i) }
    const xs: [u32; 4] = [for i in 0..4 { make(i = i).x }]  // A004 under Scattered
    ```

13. **`property` cannot generate views of structs (`X003`).** `Products/Trials.cs` `Edges.Makes` allows only scalar integer and fixed-point view elements (`Flocks`, `Neighborhoods`).

    ```puck
    struct P { x: u32 }
    fn f(pts: [P]) -> u64 { return length(pts) }
    every(pts: [P]) { f(pts = pts) == length(pts) }  // X003
    ```

14. **`puckc prices` and `--weave` re-interpret per mode and target.** `Products/Usual.cs` runs a fixed 1,000 cases with no step-budget early stop (minimum 100 cases), and `Products/Prices.cs` re-interprets separately for inlined and separate modes and per target instead of timing one trace per target.

15. **`match` lowers to branch trees, not jump tables.** `Checker.Statements.cs` emits `if`/`else` chains (up to 16 variants) or binary searches over discriminants, with no indirect jump in PIR or `X64/`. Jump tables are needed before starting the Game Boy CPU workload (and the XPBD net remains unbuilt).
