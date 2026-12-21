# self: the paper

**This page ends** when its part is built.

PUCK goal passed f678c984ccf08a9e9967088b8e4ee3ecbf58a150 Paper written from C# front-end and vNext spec; prebuilt `puckc check` verified on `src/std/texts.puck` (7 examples, 17 `every`, 3,982 cases).

# Part 10 Paper: Compiler Front-End in Puck (`Words`, `Grammar`, `Form`)

## 1. The Path

**C# front-end we match:** [Session.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Products/Session.cs#L360) and [Program.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Program.cs#L181) call `Parser.Parse` ([Parser.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Parser.cs#L54)), which runs `Lexer.Scan` ([Lexer.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Lexer.cs#L23): UTF-16/bidi scan `:25-33`, trivia `:37-44`, `Quoted` `:56`, `Lines` `:139`, `One` `:170`, `DigitsOf`/`Number` `:263-294`), then descends through `File` (`:371`), `ModuleItems` (`:474`), `Type` (`:1014`), `Block`/`Statement` (`:1082,1180`), and precedence climbing `Climb`/`Prefix`/`Postfix` (`:1636-1845`), closing nodes via `Close` (`:185`) into flat `Tree` arrays ([Syntax.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Syntax.cs#L23-L39)). `Formatter.Format` ([Formatter.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Formatter.cs#L15)) maps `Tree` via `Of`/`Body`/`Several`/`Operators` (`:166-286`) into a Wadler `Doc` IR rendered iteratively by `Page` (`:300`), `Filled` (`:373`), and `Fits` (`:393`).

**Puck compilation path for `src/compiler/`:** Closest existing constructs are `Texts.Writer` ([texts.puck](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/src/std/texts.puck#L10-L14)) and `Reader.Cursor` ([reader.puck](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/src/node/reader.puck#L5-L8)). Views and cursor structs pass [Checker.Views.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Checker.Views.cs#L50) and [Types.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Types.cs#L217-L220) (`HoldsView`/`IsPlace`), lower in [Lowering.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Lower/Lowering.cs#L38), run `every`/`example` in [Trials.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Products/Trials.cs#L338), and link natively via [Program.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Program.cs#L214) (as in [StdLaws.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Laws/StdLaws.cs#L10)). Zero C# compiler edits are needed.

## 2. What an Author Writes

**Program 1 (`Words.scan`):** Flat `Token` (no embedded `[u8]` view) plus a caller-owned decoded-value byte pool:

```puck
export enum TokenKind: u8 { End = 0 Name = 1 Number = 2 String = 3 Unknown = 4 /* ...39 kinds matching Lexer.cs:6 */ }
export struct Token { kind: TokenKind start: u32 length: u32 trivia: u32 value_start: u32 value_length: u32 }
export struct LexOut { tokens: u32 values: u32 errors: u32 overflow: bool }

export fn scan(source: [u8], tokens: &[Token], values: &[u8], errors: &[Diag]) -> LexOut {
  var at: u32 = 0
  var count: u32 = 0
  while at < length(source) bound Views.most { /* skip trivia, decode one token, emit into tokens[count] */ }
  // Emit TokenKind.End carrying trailing trivia, return LexOut
}
```

**Program 2 (`Grammar.parse`):** Iterative state machine using explicit `stack([Frame; 200])` and flat `Node`/`children` views:

```puck
export struct Node { kind: SyntaxKind children: u32 count: u32 first: u32 end: u32 }
export struct ParseOut { nodes: u32 children: u32 errors: u32 compounds: u32 overflow: bool }

export fn parse(
  source: [u8], tokens: [Token], values: [u8],
  nodes: &[Node], children: &[i32], pending: &[i32],
  compounds: &[Pair], errors: &[Diag],
) -> ParseOut {
  let frames = stack([Frame; 200])
  // Explicit dispatch loop (File, Module, Type, Block, Statement, Climb) bounded by Views.most;
  // Close() copies pending[mark..] to children[], writes Node, pushes ~node_id onto pending[].
}
```

**Program 3 (`Form.format` on [stores.puck](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/worlds/nightshift/stores.puck#L22-L32), before -> after):**

```puck
// Before (unformatted Night Shift excerpt):
export fn load(own:&State,at:fixed64x2,space:u8 in 0..=4)->u8 in 0..=space{for i in 0..3{let crate=depots[i]
if any(abs(at-crate)>1){continue}
if Greenhouse.reaches(at=at,crate=crate){let n=min(space,own.stock[i])
own.stock[i]-=n
return n}}
return 0}

// After `Words.scan` -> `Grammar.parse` -> `Form.format`:
export fn load(own: &State, at: fixed64x2, space: u8 in 0..=4) -> u8 in 0..=space {
  for i in 0..3 {
    let crate = depots[i]
    if any(abs(at - crate) > 1) { continue }
    if Greenhouse.reaches(at = at, crate = crate) {
      let n = min(space, own.stock[i])
      own.stock[i] -= n
      return n
    }
  }
  return 0
}
```

**Token arrays and flat tree for one small program** (`52` UTF-8 bytes, LF endings):

```puck
module Add
fn inc(x: u32) -> u32 {
  return x + 1
}
```

```text
tokens[0..18] = (kind, start, len, trivia)  [value_start=0, value_length=0 for all]
  0:(Name,0,6,0)       1:(Name,7,3,1)       2:(Name,11,2,1)      3:(Name,14,3,1)
  4:(OpenParen,17,1,0) 5:(Name,18,1,0)      6:(Colon,19,1,0)     7:(Name,21,3,1)
  8:(CloseParen,24,1,0) 9:(Arrow,26,2,1)   10:(Name,29,3,1)     11:(OpenBrace,33,1,1)
 12:(Name,37,6,3)     13:(Name,44,1,1)     14:(Plus,46,1,1)     15:(Number,48,1,1)
 16:(CloseBrace,50,1,1) 17:(End,52,0,1)

nodes[0..12] = (kind, children, count, first, end)     children[0..29] (negative = ~node_id)
  0:(NamedType,  0, 1,  7,  8)   [7]
  1:(Parameter,  1, 3,  5,  8)   [5, 6, ~0]
  2:(Parameters, 4, 3,  4,  9)   [4, ~1, 8]
  3:(NamedType,  7, 1, 10, 11)   [10]
  4:(Name,       8, 1, 13, 14)   [13]
  5:(Number,     9, 1, 15, 16)   [15]
  6:(Binary,    10, 3, 13, 16)   [~4, 14, ~5]
  7:(Return,    13, 2, 12, 16)   [12, ~6]
  8:(Block,     15, 3, 11, 17)   [11, ~7, 16]
  9:(Function,  18, 6,  2, 17)   [2, 3, ~2, 9, ~3, ~8]
 10:(Module,    24, 3,  0, 17)   [0, 1, ~9]
 11:(File,      27, 2,  0, 18)   [~10, 17]
```

**Two mistakes an author makes:**
1. Writing recursive descent (`fn expr(...) { ... expr(...) }`) -> `error E004: \`expr\` calls itself` ("The checker cannot bound stack use across recursive calls. Rewrite the recursion as a loop.").
2. Omitting `bound` on a scan/parse loop (`while at < n { ... }`) -> `error S005: \`while\` loop requires \`bound N\` (or \`unbounded\` in node code)`. (Also, putting `text: [u8]` inside `Token` makes `[Token]` `IsPlace`, hitting `T026: Type \`[Token]\` cannot be stored here` in `struct Parser`.)

## 3. What It Becomes — and What the Language Lacks

Nothing new is added to Bound, PIR, or layout. `Token` (24 B), `Node` (20 B), `children: &[i32]`, and `Form`'s flat `Doc` arena (`docs: &[Doc]`, `doc_parts: &[u32]`, explicit `Work`/`Fit` stacks matching [Formatter.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Formatter.cs#L310)) lower directly to ordinary indexed loads/stores, bounded loops, and `match` switches, working immediately in the interpreter, x64, `every`, and `puckc plant`.

**What the language lacks, dearest first:**
1. **Cross-variable facts (Part 3 — dearest):** Without `where used <= length(out)` or `where first <= end`, every push/slice in `Words`/`Grammar`/`Form` needs defensive `else { full = true; return }` checks (dozens of sites). Part 3 eliminates this noise directly.
2. **Text & word tables:** No UTF-8 scalar/width helpers in `std`, and no `[u8]` views in `const` tables, forcing packed byte strings + offset tables or `Views.equal` chains for `Reserved`, `Items`, `Suffixes`, and `Nearest`.
3. **Growing lists / arenas:** No dynamic buffer and the 1 MiB `stack` limit force callers to pre-size ~8 parallel views (`tokens`, `values`, `nodes`, `children`, `pending`, `compounds`, `diags`, `docs`). Part 1's fixed state pools with handles do not replace local growable buffers.
4. **Recursion (`E004`):** Forces manual `Frame` stacks (`stack([Frame; 200])`) for `Grammar` and `Form.Of`.
5. **Closures (Part 4):** `Parser.Skip(stop)` and `NameList(ends)` need enum-tagged dispatch instead of inline predicates; Part 4 keeps one clear helper at zero cost. (Also no scalar `&u32` refs, requiring cursor structs.)

## 4. Files

New files only; **no shared C# files modified** (the lead builds the C# comparison harness):
- `experimental/vNext/src/compiler/tables.puck`: keyword/suffix tables, UTF-8 scalar decoding/column width, Damerau-Levenshtein `nearest`.
- `experimental/vNext/src/compiler/words.puck`: `TokenKind`, `Token`, `scan`, `every`/`example`.
- `experimental/vNext/src/compiler/grammar.puck`: `SyntaxKind`, `Node`, `parse`, `every`/`example`.
- `experimental/vNext/src/compiler/form.puck`: `Doc` arena, `format`, `///` reflow, `every`/`example`.

## 5. Three Faults to Plant

1. **`Words.digits_of`:** Check hex digits before `Suffixes` (mis-splits `0.5fixed64` / `0x1f`) -> caught by `Words` `example` + `every` lossless byte-reconstruction law (`sum(trivia + length) == length(source)`) and C# corpus token diff.
2. **`Grammar.climb`:** Climb right operand at `p` instead of `p + 1` (makes `a - b - c` right-associative) -> caught by `Grammar` `example` tree-shape assertions, lossless `to_text == source`, and C# tree diff across all 100 files.
3. **`Form.fits` (wrong *by a little*):** Check `left > 0` instead of `left >= 0` (breaks a 120-column line) or count UTF-8 bytes instead of scalar columns in `///` reflow -> caught by exact 120-column + non-ASCII `///` `example`, idempotence `every`, and C# `Formatter.Format` diff across all 100 files.

## 6. What `self.md` Has Wrong, and Decisions Otherwise

1. **UTF-8 bytes vs. UTF-16 code units:** `self.md` asks for byte views with the same spans/trivia as C#, yet [Source.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Source.cs#L3) and [Lexer.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Lexer.cs#L13) count UTF-16 code units, [Formatter.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Formatter.cs#L339) measures 120 columns via `string.Length`, and **42 of 100** `.puck` files in `src/` and `worlds/` contain non-ASCII UTF-8 bytes (`—`, `’`, `²`). **Decision:** `Words`/`Grammar` emit UTF-8 byte offsets (matching `spec/lang.md §1`), `Form` counts Unicode scalar columns (matching UTF-16 on BMP), and the C# comparison harness maps UTF-8 <-> UTF-16 spans rather than computing UTF-16 offsets in Puck.
2. **More than three arrays:** `Tree` ([Syntax.cs](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/bootstrap/Compiler/Front/Syntax.cs#L31-L39)) also carries decoded string/char `values`, `compounds`, `doubled`, `meant`, `lost`, `muddled`, and `diags`. **Decision:** Pass flat caller views for these plus `overflow: bool` in the return structs.
3. **Broken-file recovery parity in one hour:** ~45% of `Parser.cs` (1,881 lines) is typo/indentation heuristics (`Slip`, `Nearest`, `Outdented`/`skew`, `Muddled`, `Edit` synthesis). **Decision:** Deliver exact token/tree/format parity on all 100 valid files (1.29 MB; C# baseline in [times.txt](file:///D:/Source/ByteTerrace/Puck/.claude/worktrees/self/experimental/vNext/spec/times.txt#L4-L11): `9.1 ms` std, `17.7 ms` node) plus core `L001`–`L011`/`S001`–`S010` spans first; layer heuristic recovery second.
4. **Parallel syntax changes (Parts 1–4):** Target `HEAD` grammar first; add `script`/`wait`, `where` facts, `fn(...)`, and populations once Parts 1–4 land.

---

**Hand-off:** No defects fixed or commits made (paper-only turn). Outstanding: await lead's go to implement `src/compiler/` and benchmark against C#. Tooling note: C# builds are blocked in sandbox, while prebuilt `puckc.dll` ran cleanly.

PUCK converged

