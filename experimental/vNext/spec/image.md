# Image

[PKM](../bootstrap/Formats/Pkm.cs) holds code for the stub to map.
The OS loads the selector and stub as [executables](executables.md).

## 1. What an image is

An image contains machine code and constants. Its [interface](plan.md#1-products-and-their-keys)
and [shaders](frame.md) are separate products.

## 2. Layout of the file

Little-endian fixed records with no strings:

```
off  size  field
0    8     magic 50 55 43 4B 50 4B 4D 02 ("PUCKPKM", version 2)
8    4     header size = 96
12   4     flags = 1 for a raw module, 0 otherwise
16   4     isa: 1 or 2 (spec/abi.md §1)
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
96         m import records (80 bytes each), n export records (48 bytes each),
           text bytes (text size), zero padding to 16, const bytes (const size); file ends here
```

- **Import record (80 bytes):** `interface[32]`, `signature[32]` (`spec/abi.md` §4), `u32 kind`, `u32 word0`,
  `u32 word1`, `u32 0`, owning slot `i` at `binding RVA + 8i`. Invalid kinds fail with `PKM07`. The compiler emits kind `1` **function imports** first
  (`word0 = ordinal`, `word1 = 0`), then kind `3` **platform imports** (`interface = 0`, `signature` = `c` signature
  hash, `word0` = System V thunk RVA and `word1` = Win64 thunk RVA, distinct and 16-aligned inside text, nonzero signature, `PKM13`), then one of kind `4`
  if a loop runs on [several cores](abi.md#8-a-loop-on-several-cores) (the signature of the stub's `split`, all else zero; `PKM14` on invalid fields, except `PKM10` for nonzero `word1` in C# and `PKM23` at map time for a wrong signature in the stub), then kind `2`
  **data cells** (`interface`, `signature` and `word0` all zero, `PKM08`; `word1` zero, `PKM10`).
- **Export record (48 bytes):** `u32 ordinal` (equal to its index from 0, `PKM05`), `u32 kind = 1` (`PKM03`),
  `u32 offset` (16-aligned in text), `u32 size` (at least 1, `offset + size ≤ text size`, `PKM06`), `signature[32]`.
- **Unwind rows:** 4-aligned inside const, sorted non-overlapping Windows x64 `RUNTIME_FUNCTION` records `{u32 begin,
  u32 end, u32 unwind_info}` (`begin < end ≤ text size`, 4-aligned `UNWIND_INFO` with at least 4 bytes inside const, `PKM09`; emitters write version 1);
  one per non-leaf function. Windows registers the rows. Linux uses frame pointers.
- **Check order.** Refuse at the first failure. Check magic (`< 8` bytes `PKM01`, wrong magic `PKM02`), header fields in offset order (`PKM03`), reserved header bytes 88..96 (`PKM10`), derived
  RVAs (`PKM04`), mapped extent (`PKM12`), table fit (`PKM01`), import records (`PKM07`/`08`/`10`/`13`/`14`), export records (`PKM03`/`05`/`06`),
  text, pre-const padding (`PKM10`), const, trailing bytes (`PKM11`), unwind rows (`PKM09`).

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

Verify the plan digest and choose [one image per entry](abi.md#1-the-puck-abi).
Check ISA, reject raw world images and match each import to a slot in order.
Functions require a code entry and ordinal; other kinds use the sentinel targets in [plan §2](plan.md#the-sim-section-in-order).

1. Reserve page-aligned extents. Commit RW and copy text and constants.
2. Check interface and signature before binding a function to its export
   address. Identical pointer signatures can hide incompatible layouts.
   Data gets a fresh 64-byte zeroed cell, platform calls the local thunk,
   and `split` the matching stub entry.
3. Apply §3 protections. On Windows flush the instruction cache and register
   unwind data. Roll back the entire mapping on failure. Nothing may run
   before sealing completes.

## 6. What the stub refuses

`PKM20` means plan or image bytes could not be verified or obtained. `PKM21` covers invalid plans and slot or
ordinal mismatches. `PKM22` and `PKM23` distinguish interface and signature mismatches. `PKM24` rejects a raw image
in a world plan. Status 100 means OS allocation, protection or registration failed, or the store refused a read.
Status 101 means the code pool could not supply an extent (`BUD04`).

## 7. Retirement

The node waits out GPU use before retiring the plan. Once workers have passed its epoch (`abi.md` §6), delete
registered unwind rows (`RtlDeleteFunctionTable`), decommit and return the extents, release cell storage and
drop object views. Never `MEM_RELEASE` a subrange of the reserved pool.
