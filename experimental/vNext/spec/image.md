# Image

PKM is the OS-independent code container for compiled modules (`bootstrap/Formats/Pkm.cs`). Only the selector and stub
use PE32+ or ELF64 (`spec/executables.md`).

## 1. What an image is

A module compiles to a pre-link **image** (its x86-64 code and constants, named by the SHA-256 of its exact bytes with
no source or compiler metadata) and an **interface** (`spec/plan.md` §1). GPU shaders are separate SPIR-V products
(`spec/frame.md`), and only executables import OS libraries directly.

## 2. Layout of the file

Little-endian fixed records with no strings:

```
off  size  field
0    8     magic 50 55 43 4B 50 4B 4D 01 ("PUCKPKM", version 1)
8    4     header size = 96
12   4     flags = 0
16   4     isa = 1 (spec/abi.md §1)
20   4     page = 4096
24   32    interface hash of the module's interface product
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
  hash, `word0` = System V thunk RVA and `word1` = Win64 thunk RVA, both 16-aligned inside text, `PKM13`), then kind `2`
  **data cells** (`interface`, `signature`, `word0` and `word1` all zero, `PKM08`).
- **Export record (48 bytes):** `u32 ordinal` (equal to its index from 0, `PKM05`), `u32 kind = 1` (`PKM03`),
  `u32 offset` (16-aligned in text), `u32 size` (at least 1, `offset + size ≤ text size`, `PKM06`), `signature[32]`.
- **Unwind rows:** 4-aligned inside const, sorted non-overlapping Windows x64 `RUNTIME_FUNCTION` records `{u32 begin,
  u32 end, u32 unwind_info}` (`begin < end ≤ text size`, 4-aligned version-1 `UNWIND_INFO` inside const, `PKM09`);
  unused on Linux.
- **Check order:** magic (`< 8` bytes `PKM01`, wrong magic `PKM02`), header fields in offset order (`PKM03`), derived
  RVAs (`PKM04`), mapped extent (`PKM12`), table fit (`PKM01`), import records, export records, pre-text padding
  (`PKM10`), text, pre-const padding (`PKM10`), const, trailing bytes (`PKM11`), unwind rows (`PKM09`).

## 3. Mapped layout

| RVA | Section | Protection once sealed |
|---|---|---|
| `[0, round(text size, 4096))` | text, zero-filled to the page | RX |
| `[const RVA, binding RVA)` | const, zero-filled to the page | R |
| `[binding RVA, binding RVA + round(8m, 4096))` | `m` `u64` binding slots | R |

All derived RVAs, table lengths and `extent = binding RVA + round(8m, 4096)` are computed in `u64` without wrapping and
must stay below `2^31 − 4096` (`PKM12`) so `rip`-relative references reach. Text and const carry no relocations, and no
page is ever writable and executable at once.

## 4. Mapped bindings

A **mapped binding** is one copy of an image's text and const with one sealed binding page (`spec/plan.md` §2). Distinct
code-table entries of one image allocate separate copies in the `code` pool (`spec/budget.md` §5).

## 5. The two-phase map (`host.map`)

The plan and every image it names must already be verified in the local store.
1. **Check:** read the plan and each entry's ISA-matching image, verifying one slot per import in order (`0xFFFFFFFF`/0
   for kind 2, `0xFFFFFFFE`/0 for kind 3, valid code entry and matching ordinal for kind 1; else `PKM21`).
2. **Assign bases:** allocate page-aligned `extent` bytes per entry from the image pool, commit RW, and copy text and
   const.
3. **Seal bindings:** fill each slot with `target base + export offset`, a fresh zeroed 64-byte cell address, or
   `own base + platform thunk offset`; protect text RX and const/slots R; on Windows call `FlushInstructionCache` and
   `RtlAddFunctionTable`.
4. Any failure unmaps everything mapped in this call, leaving the running plan untouched.

## 6. What the stub refuses

`host.map` refuses unverified image digests (`PKM20`), missing or out-of-range slot targets (`PKM21`), interface hash
mismatches (`PKM22`), signature hash mismatches (`PKM23`), OS page allocation failure (status 100), and image-pool
exhaustion (status 101, reported by the node as `BUD04`).

## 7. Retirement

Bindings retired with `host.unmap` are unmapped once no live plan names them, GPU work has passed, and every
stub-created thread has reached a quiescent point (`spec/abi.md` §6). Unmapping calls `RtlDeleteFunctionTable` on
Windows, makes pages RW, zeroes them and returns them to the image pool without `MEM_RELEASE`.

## 8. Ahead-of-time linking

Open: ahead-of-time-linked code tables for platforms without the `maps code` capability (`PKM25`, `spec/abi.md` §5).

## Refusals

| Code | Text |
|---|---|
| `PKM02` | `magic is not PUCKPKM version 1; this is not a PKM image, or it is from a newer compiler` |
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

Other PKM refusal codes (`Pkm.cs`, `stub.puck`): `PKM01`, `PKM03`, `PKM09`, `PKM20`, `PKM21`, `PKM25`.

## Vectors

[`image/`](vectors/README.md#image) covers runnable x86-64 images, unwind rows, `PKM01`–`PKM13` refusals, and `image/bindings` (`PKM21`–`PKM23`).
