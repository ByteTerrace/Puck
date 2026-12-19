# Image

PKM is the OS-independent code container for compiled modules (`bootstrap/Formats/Pkm.cs`). The OS starts
the selector and stub as PE32+ or ELF64 executables (`executables.md`).

## 1. What an image is

A module compiles to a pre-link **image** (its x86-64 code and constants, named by the SHA-256 of its exact bytes with
no source or compiler metadata) and an **interface** (`spec/plan.md` §1). GPU shaders are separate SPIR-V products
(`spec/frame.md`), and only executables import OS libraries directly.

## 2. Layout of the file

Little-endian fixed records with no strings:

```
off  size  field
0    8     magic 50 55 43 4B 50 4B 4D 02 ("PUCKPKM", version 2)
8    4     header size = 96
12   4     flags = 1 for a raw module, 0 otherwise
16   4     isa = 1 (spec/abi.md §1)
20   4     page = 4096
24   32    binding interface hash (plan.md §1)
56   4     text size, bytes (text is at RVA 0)
60   4     const RVA = round(text size, 4096)
64   4     const size, bytes
68   4     binding RVA = const RVA + round(const size, 4096)
72   4     import count m (one binding slot each)
76   4     export count n
80   4     unwind RVA: first RUNTIME_FUNCTION row inside const (0 when count is 0)
84   4     unwind count
88   8     zero
96         m import records (80 bytes each), n export records (48 bytes each), zero padding to 16,
           text bytes (text size), zero padding to 16, const bytes (const size); file ends here
```

- **Import record (80 bytes):** `interface[32]`, `signature[32]` (`spec/abi.md` §4), `u32 kind`, `u32 word0`,
  `u32 word1`, `u32 0`, owning slot `i` at `binding RVA + 8i`. The compiler emits kind `1` **function imports** first
  (`word0 = ordinal`, `word1 = 0`), then kind `3` **platform imports** (`interface = 0`, `signature` = `c` signature
  hash, `word0` = System V thunk RVA and `word1` = Win64 thunk RVA, distinct and 16-aligned inside text, nonzero signature, `PKM13`), then kind `2`
  **data cells** (`interface`, `signature`, `word0` and `word1` all zero, `PKM08`).
- **Export record (48 bytes):** `u32 ordinal` (equal to its index from 0, `PKM05`), `u32 kind = 1` (`PKM03`),
  `u32 offset` (16-aligned in text), `u32 size` (at least 1, `offset + size ≤ text size`, `PKM06`), `signature[32]`.
- **Unwind rows:** 4-aligned inside const, sorted non-overlapping Windows x64 `RUNTIME_FUNCTION` records `{u32 begin,
  u32 end, u32 unwind_info}` (`begin < end ≤ text size`, 4-aligned version-1 `UNWIND_INFO` inside const, `PKM09`);
  one per non-leaf function. Windows registers the rows. Linux uses frame pointers.
- **Check order.** Refuse at the first failure. Check magic (`< 8` bytes `PKM01`, wrong magic `PKM02`), header fields in offset order (`PKM03`), derived
  RVAs (`PKM04`), mapped extent (`PKM12`), table fit (`PKM01`), import records, export records, pre-text padding
  (`PKM10`), text, pre-const padding (`PKM10`), const, trailing bytes (`PKM11`), unwind rows (`PKM09`).

## 3. Mapped layout

| RVA | Section | Protection once sealed |
|---|---|---|
| `[0, round(text size, 4096))` | text, zero-filled to the page | RX |
| `[const RVA, binding RVA)` | const, zero-filled to the page | R |
| `[binding RVA, binding RVA + round(8m, 4096))` | `m` `u64` binding slots | R |

Compute RVAs and table sizes in `u64` without wrapping. Only the mapped extent, `binding RVA + round(8m, 4096)`,
must stay below `2^31 − 4096` (`PKM12`) for `rip`-relative reach. Mapping never patches text or const.
No page is writable and executable at once.

## 4. Mapped bindings

Instances share a mapped binding only by naming the same code entry. Each entry gets its own text, const,
slots and cells even when another names the same image. The same code can thus call different implementations.

## 5. The two-phase map (`host.map`)

`host.map` opens and verifies the plan by digest. If mapping lacks a verified image, the stub tries to fetch the images and retries mapping once.
1. **Check:** read the plan and each entry's ISA-matching image. Refuse a raw image in a world (`PKM24`). Verify one slot per import in order (`0xFFFFFFFF`/0
   for kind 2, `0xFFFFFFFE`/0 for kind 3, valid code entry and matching ordinal for kind 1; else `PKM21`).
2. **Assign bases:** allocate page-aligned `extent` bytes per entry from the image pool, commit RW, and copy text and
   const.
3. **Seal bindings.** For functions check the target interface, existence of the ordinal, then the export signature.
   A pointer signature alone cannot distinguish two layouts of a shared struct. Write `target base + export offset`
   for functions, a fresh zeroed 64-byte cell address for data, and `own base + platform thunk offset` for kind 3.
   Protect text RX and const and slots R. On Windows flush the instruction cache and call `RtlAddFunctionTable`.
4. On failure undo this entire mapping. Run nothing until sealing succeeds.

## 6. What the stub refuses

`PKM20` means plan or image bytes could not be verified or obtained. `PKM21` covers invalid plans and slot or
ordinal mismatches. `PKM22` and `PKM23` distinguish interface and signature mismatches. Status 100 means OS
allocation, protection or registration failed. Status 101 means the code pool could not supply an extent (`BUD04`).

## 7. Retirement

The node waits out GPU use before retiring the plan. Once workers have passed its epoch (`abi.md` §6), delete
registered unwind rows (`RtlDeleteFunctionTable`), decommit and return the extents, release cell storage and
drop object views. Never `MEM_RELEASE` a subrange of the reserved pool.

## 8. Ahead-of-time linking

Open: without `maps code`, switch only among bindings linked into the executable. Refuse missing code (`PKM25`).

## Refusals

| Code | Text |
|---|---|
| `PKM02` | `magic is not PUCKPKM version 2; rebuild the image with the current compiler` |
| `PKM04` | `{rva} is {value} but the layout gives {expected}: const starts at the page after text and binding at the page after const; rebuild the image` |
| `PKM05` | `export {i} has ordinal {ordinal}; ordinals are dense from 0 in the interface's order, so renumber them` |
| `PKM06` | `export {i} at offset {offset} (size {size}) is not a 16-aligned function inside text; rebuild the image` |
| `PKM07` | `import {i} has kind {kind}; kinds are 1 (function), 2 (data cell) and 3 (platform thunk)` |
| `PKM08` | `data-cell import {i} has a non-zero interface, signature or ordinal; a data cell names nothing, so zero them` |
| `PKM10` | `{what} is not zero; padding and reserved bytes are always zero` |
| `PKM11` | `the image has {n} bytes after its const section; nothing follows const, so remove them` |
| `PKM12` | `the image's mapped extent {extent} is not below 2^31 - 4096, so rip-relative references would not reach; split the module` |
| `PKM13` | `platform import {i} names its System V thunk at {sysv} and its Win64 thunk at {win64}, which are not two 16-aligned functions inside text, or it names an interface or no signature; rebuild the image` |
| `PKM22` | `slot {slot} of code entry {entry} imports interface {want} but its target has interface {got}; recompose against the locked interface` |
| `PKM23` | `slot {slot} of code entry {entry} expects signature {want} but export {ordinal} has {got}; recompile the importer against the interface` |
| `PKM24` | `world code entry {entry} is raw; use views and recompose` |

## Example of a leaf

An x86-64 function returning 42 has six text bytes, `b8 2a 00 00 00 c3`. Export 0 starts at RVA 0 and
covers all six bytes. With no constants, imports or unwind rows, const RVA, binding RVA and mapped
extent are all 4,096. The last two sections take no pages.
