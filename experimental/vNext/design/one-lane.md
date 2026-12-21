# One lane

**Fold `TxN` to `T` at instantiation when `N = 1`.**

## 1. Text for `spec/lang.md`

Replace lines 312–313 and 324–325, respectively.

> **Lanes.** `N in 1..=4` covers numbers and vectors. At `N = 1`, `TxN`, `fixed64xN` and `unit(T)xN` mean `T`, `fixed64` and `unit(T)` everywhere, including conversions. The four widths for `i32` are `i32`, `i32x2`, `i32x3` and `i32x4`.

> - In the body `N` is a bare integer.

Replace lines 395–396.

> Three built-ins work at every width. For a number `e`, read `sum(e)` as `(e)`. For a comparison `c` of two numbers, read `all(c)` and `any(c)` as `(c)`. Apply these rules everywhere, before inferring a literal's type, proving bounds or rounding. A module's own declaration takes precedence.

## 2. Where the distinction lives

Compiler paths start at `bootstrap/Compiler`, checker files at `Front`.

- `Checker.Generics.cs:199–211,239` already folds the type. Rules that read source syntax still see `sum`. Vector names start at two (`Checker.cs:586,1229–1235`). `N` remains a value (`Checker.Constants.cs:15`, `Checker.Expressions.cs:743`) and a version key (`Checker.Generics.cs:8–10,41,123–133,409`). Zero means no lane parameter. Preserve inference, signature checks and shared `else` (`Checker.Generics.cs:136,155,278,312,352–355,512,582–622`).
- Resolve callees and labels per version (`Checker.Calls.cs:49–58,132–135`). Solve lane counts from headers, arguments, destinations and tuples (`Checker.Expressions.cs:318,647`). Never infer input width from a reduction’s result. For built-in reductions require numeric operands and, for `all` and `any`, comparison syntax. Replace scalar reductions with their operands here. `sum((v,v))` still adds two lanes at `N = 1`. Literal inference, proofs and lowering share this tree with original spans.
- Resolve conversions by target type (`Checker.Generics.cs:247–252`, `Checker.Calls.cs:61,1498–1522`). Delete `Checker.Calls.cs:85–87`, `OneLane`, scalar probes, `OneNumber`, scalar rebuilding and `Exacted` (`Checker.Lanes.cs:22,32–46,53–70,98–117,128–161,317–347`). Keep vector evaluation order (`Checker.Lanes.cs:162–174,206,258`).
- Delete `Spined` and both walks through scalar `sum` (`Checker.Expressions.cs:1726–1743,1827–1837`). Ordinary comparisons (`Checker.Expressions.cs:1564–1569`) and `Ring` see the operand. Keep vector sums in `Checker.Expressions.cs:562,1647,1707` and `Checker.Calls.cs:1210`. Preserve literal folding and broadcast (`Checker.Expressions.cs:2304,2313`, `Checker.Calls.cs:1329,1616`, `Checker.Lanes.cs:263`).
- Preserve scalar bounds, coefficients, packing and rounding (`Formula.cs:81–88,205,216,242,256,335`), wide arithmetic and construction (`Lower/Formulas.cs:183,197,213,558,670`), shown values and shaders (`Lower/Lowering.cs:1020,1027`, `bootstrap/SpirV/Emitter.cs:34`).
- `bootstrap/Pir/Model.cs:7–11,22` already gives `Vec(k,1) == Of(k)`. Keep `bootstrap/Formats/Kinds.cs:18` and PIR `Parser.cs:254`, `Text.cs:156`, `Interpreter.cs:123,132`, `Verifier.cs:439,466–474` and `spec/pir.md:23`. `vec` requires at least two lanes.
- Keep scalar layout (`Types.cs:229`, `bootstrap/Pir/Verifier.cs:76`, `bootstrap/Formats/Layout.cs:290`), interface counts (`Products/Interface.cs:96,169,237,285`) and flattened signatures (`Checker.cs:1199–1215`, `X64/Linker.cs:213`, `X64/Machine.cs:492`, `bootstrap/Formats/Abi.cs:27,114`, `spec/abi.md:117–125`).
- All six `src/std` declarations stand. `vectors.puck:115–128` tests scalar `mix`. `springs.puck:6–15,124–159` passes four numbers in `Spring(1)` to `follow`. `chance.puck:46,123,139–146` passes numbers to `pcg3d` from `hash3` and `hash2`. Zero and seed fills are exact.

## 3. What changes

- For raw input `1`, `fixed64(v/2)*2` returns `0` but `fixed64xN(v/2)*2` returns `1`. Rounding half a step to even before doubling changes the generic result’s low byte from `01` to `00`. Layout and ABI stay fixed.
- Accept plain `sum` (`T001`), `all` and `any` (`T007`) like their generic forms. Accept `i64xN(v)` (`T001`) like `i64(v)`.
- `sat(sum(v))` emits an invalid `i32` to `i32` conversion at one lane, `PIR04` (`Checker.Lanes.cs:79`, `Checker.Calls.cs:1599`, `bootstrap/Pir/Verifier.cs:523`). Expect `T019` like `sat(v)`. Expect `sat(sum(v+v))` (`R001` today) to pass like `sat(v+v)`.
- The spelling `i32x1` keeps `N001`. Suggest `i32` (`Checker.cs:1442`). Keep `f'fixed64x1` internal. `unsigned(T)xN` still gives duplicate signatures (`T040`). Replace `i32x1` and `u32x1` there with `i32` and `u32` at `N = 1` (`Checker.Generics.cs:315,368,386,572`, `Products/Ask.cs:114`, `Products/Prices.cs:158`, `spec/prices.txt:84,88,219,256`).

Reproduce at `0de962e5a0c8` from `experimental/vNext` in PowerShell.

```powershell
puck lease heavy --holder one-lane-codex -- puck lease build --wait 35 --holder one-lane-codex -- dotnet build bootstrap/Laws/Laws.csproj -c Release -v:normal
@'
#I "bootstrap/Compiler/bin/Release/net11.0"
#r "Puck.Formats.dll"
#r "Puck.Pir.dll"
#r "puckc.dll"
open Puck.Compiler
let test (t:string) r e =
    let n = if t.EndsWith("xN") then " where N in 1..=1" else ""
    let a = t.Replace("xN","")
    let s = $"raw module M\nfn f(v: {t}) -> {r}{n} {{ return {e} }}\nfn c(v: {a}) -> {r} {{ return f(v = v) }}\n"
    let m = Session(null).Check([|Source("M.puck",s)|])
    for d in m.Diagnostics do printfn "%s %s" d.Code d.Problem
    if m.Succeeded then printfn "%A" (Puck.Pir.Interpreter(m.Modules["M"].Pir, Array.zeroCreate 512).Call("c",[|[|1I|]|]))
let d = "fn f(v: unsigned(T)xN) -> unsigned(T)xN where T in i32, u32, N in 1..=1 { return v }"
printfn "%s" (Session(null).Check([|Source("M.puck","raw module M\n"+d+"\n")|]).Diagnostics[0].Problem)
for t in ["fixed64";"fixed64xN"] do test t "fixed64" (t+"(v / 2) * 2")
test "i32x1" "i32" "v"
for e in ["sat(v)";"sat(v+v)"] do test "i32" "i32" e
for t in ["i32";"i32xN"] do
    for e in ["sum(v)";"sat(sum(v))";"sat(sum(v+v))"] do test t "i32" e
    for e in ["all(v>0)";"any(v>0)"] do test t "bool" e
    test t "i64" ("i64"+t.Substring(3)+"(v)");;
#quit;;
'@ | dotnet fsi --readline- --quiet
```

## 4. At one lane

- Indexing `v[0]` fails with `T020`, `v.x` with `N010` (`Checker.Expressions.cs:1102,1157`, `Checker.Statements.cs:618,1045`).
- `sum(e)` is `e` through `wrap`, `sat` and comparisons past 128 bits.
- `all(c)` preserves both branches’ facts about `c`.
- `any(c)` preserves both branches’ facts about `c`.
- `TxN(s)` becomes `T(s)`. Wider fills still evaluate once.
- `length` rejects numbers and vectors. Use `N` (`Checker.Calls.cs:1109–1112`).
- A number selects the one-lane overload. Calls never fill implicitly.
- The struct `Spring(1)` stays distinct with scalar members (`Checker.Structs.cs:47,68,114`).
- `bits(i32xN)` gives `32`. Use `bits(T)` across widths (`Checker.Calls.cs:1004`).
- `raw` returns one `i64`. Reverse conversions preserve lane count (`Checker.Calls.cs:862–872`).
- `T(v)` converts each input lane. Fixed-point conversions round.
- `usual` draws one number (`Checker.Usual.cs:53`, `Products/Usual.cs:402`).
- `every` tries each eligible version except `float32` (`Checker.Statements.cs:460`, `Products/Trials.cs:53`).
- Shaders use scalars without exact widening (`Checker.Expressions.cs:1564,1692`).

## 5. Parity without a seed

Add `front/one-lane` beside `bootstrap/Laws/Runner.cs:14`. Keep `LaneLaws.cs:28–36,91–147,152–214` and `WidthLaws.cs:144`.

Route expression and statement dispatch (`Checker.Expressions.cs:263`, `Checker.Statements.cs:587`), operator and built-in tables (`Checker.Expressions.cs:1422–1431`, `Checker.Calls.cs:29–43`) and proof walks through one inventory of (rule, operand position, context). Give `Ring`, `Spine` and `CarriesExact` distinct keys for `+`. Map every key to a fixture or an explicit exclusion by exhaustive switch without a default (`Syntax.cs:5`, `Directory.Build.props:24`, `MemberLaws.cs:29`). Require a key to visit children. Fail unless both programs reach the named rule.

Cover literals, names, arithmetic, comparisons, guards, branches, loops, calls, assignments, returns, typed and untyped bindings, indices, both slice ends, `else`, rounding, overflow modes and every form above. For each shape pair passing and failing examples of `TxN` under `N in 1..=1` with `T` and literal `1`. Independently render scalar reductions both intact and as parentheses. Include a declared `sum`, mixed widths and `N = 2` controls. Compare verdict and codes per type before diagnostics merge. For accepted calls compare PIR modulo version names and results on edge inputs.

Plant three faults separately. Leave `sum` unfolded for `Ring` in `let q = v + sum(v) return q <= v` (`ExtractionLaws.cs:99`). Move plant 9 (`LetsLaws.cs:14`), which gave `R001` only for the lane version on `i32`. Leave `sum` unfolded on the comparison spine in `v >= sum(v*v)` for `i128` (expect `R001`). Skip rounding `fixed64xN(v/2)`. Require each pair to disagree.

Budget five seconds for 1,000 pairs. Checking 96 pairs (24 cases × 4) and printing accepted PIR took 123, 113 and 166 ms warm. CPU load afterwards was 81%. The full law remains unmeasured.

## 6. What would change the decision

[Mojo](https://mojolang.org/docs/reference/cheat-sheets/types-and-literals/) identifies a fixed-width number with one lane. [GLSL](https://docs.vulkan.org/glsl/latest/chapters/variables.html) starts vectors at two. [ISPC](https://github.com/ispc/ispc/blob/main/src/decl.cpp#L373-L378), [Zig](https://github.com/ziglang/zig/blob/master/test/behavior/vector.zig#L1522-L1525), [HLSL](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-vector), [Rust nightly](https://doc.rust-lang.org/nightly/std/simd/type.i64x1.html), [draft C++](https://eel.is/c++draft/simd) and [LLVM](https://llvm.org/docs/LangRef.html#vector-type) admit one-element vectors.

A distinct vector catches accidental scalar reductions and lets `first(v)` return `v.x` at every width. For `mix`, that costs a wrapper or implicit conversion. Reverse if modules need distinct scalar and vector overloads at width one or repeatedly split algorithms just to read `.x`.
