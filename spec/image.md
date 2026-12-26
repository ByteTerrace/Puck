# Image

A [PKM file](../src/compiler/images.puck) is a native module image. The
operating system starts the selector and stub as [executables](executables.md).
The stub loads PKM files into the process and connects their imports to
other code or data. For WebAssembly modules, see [Web](web.md#4-modules).

## 1. Image contents

An image contains machine code (**text**), read-only data (**const**) and
tables of imports and exports. Its [interface](plan.md#1-products-and-their-keys)
and [shaders](frame.md) are separate products. Each import requests a
**binding slot**, an 8-byte location where the stub places the address
the code will use. Slots exist only in the mapped image.

## 2. Layout of the file

The file uses [fixed records](README.md#conventions) without strings.
File offsets count bytes from the start of the file. A relative virtual
address (RVA) counts bytes from the base of the image **in memory**.
`round(size, alignment)` rounds up to the next multiple of the alignment,
leaving an exact multiple unchanged.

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

### Imports and exports

Import `i` owns the slot at `binding RVA + 8i`, counting from zero.
Each 80-byte import record contains
`D interface, D signature, u32 kind, u32 word0, u32 word1, u32 0`.
The compiler emits the following groups in table order.

| Kind | Interface and [signature](abi.md#4-signatures-and-their-hashes) | Words |
|---|---|---|
| 1 function | Target interface and function signature | Ordinal, zero |
| 3 platform | Zero and a nonzero `c` signature | System V and Win64 thunk RVAs, distinct and 16-aligned inside text |
| 4 [split](abi.md#8-parallel-loops) | Zero and the stub's `split` signature | Both zero |
| 2 [cell](abi.md#7-the-data-import-cell) | Both zero | Both zero |

An export holds `u32 ordinal, u32 kind = 1, u32 offset, u32 size, D signature`.
Ordinals count from zero. Each nonempty range starts on a 16-byte boundary
and fits in text.

### Unwind data

Windows uses `RUNTIME_FUNCTION` rows to recover the caller's stack frame.
Each row describes a [range with a frame](executables.md#1-the-image)
as `{u32 begin, u32 end, u32 unwind_info}`. These three addresses and
those in a chained `UNWIND_INFO` are RVAs. Sort the ranges by start
address, require `begin < end ≤ text size` and forbid overlaps. Both the
rows and the version-1 `UNWIND_INFO` records must be 4-byte aligned in
const. Allow at least four bytes per unwind header. Linux uses frame
pointers.

### Validation order

When decoding an image, `host.map` returns the [stub's](../src/stub/pkm.puck)
first failure in this order. Check records in file order, one at a time.

| Read or check | Failures in order |
|---|---|
| Magic | Fewer than 8 bytes (`PKM01`), wrong magic (`PKM02`) |
| Header | Fewer than 96 bytes (`PKM01`), bad size, flags, ISA or page (`PKM03`), nonzero bytes in `88..96` (`PKM10`) |
| Layout | Wrong const or binding RVA (`PKM04`), excessive extent (`PKM12`), either table cut short (`PKM01`) |
| Each import | Nonzero final word (`PKM10`), unknown kind (`PKM07`), then check that kind below |
| 1 function | Nonzero `word1` (`PKM10`) |
| 2 cell | Nonzero interface, signature or `word0` (`PKM08`), then nonzero `word1` (`PKM10`) |
| 3 platform | Invalid interface, signature or thunk RVAs (`PKM13`) |
| 4 split | Nonzero interface, zero signature or either word nonzero (`PKM14`) |
| Each export | Wrong ordinal (`PKM05`), wrong kind (`PKM03`), misaligned, empty or out-of-bounds range (`PKM06`) |
| Text, padding, const | Short text or padding (`PKM01`), nonzero padding (`PKM10`), short const (`PKM01`) |
| End of file | Trailing bytes (`PKM11`), invalid unwind table (`PKM09`) |

The [stub](../src/stub/pkm.puck) checks header fields as it
reads them, so `PKM03` can precede a later short read. It checks the
exact signature of `split` when binding (`PKM23`).

## 3. Mapped layout

| RVA | Section | Protection once sealed |
|---|---|---|
| `[0, round(text size, 4096))` | text, zero-filled to the page | RX |
| `[const RVA, binding RVA)` | const, zero-filled to the page | R |
| `[binding RVA, binding RVA + round(8m, 4096))` | `m` `u64` binding slots | R |

For example, 4,100 bytes of text, 20 bytes of constants and two imports
require 8,192 bytes for text, one page for constants and one page for
slots. The two slots start at RVAs 12,288 and 12,296. The mapped extent
is 16,384 bytes. The import and export records take space in the file
only.

Compute RVAs and table sizes in `u64` without wrapping. Only the mapped
extent, `binding RVA + round(8m, 4096)`, must stay below `2^31 − 4096`
(`PKM12`) to keep addresses in range of `rip`-relative instructions.
Mapping never patches text or const. No page is writable and executable
at once.

## 4. Mapped bindings

Instances that refer to the same code entry in one plan mapping share
its text, constants, slots and [cells](abi.md#7-the-data-import-cell).
Two distinct entries get separate copies of all four, even if they name
the same image. This lets the same compiled function call different
implementations through its slots.

## 5. The two-phase map (`host.map`)

[The stub](../src/stub/map.puck) verifies the plan digest and selects
[one image per entry](abi.md#1-the-puck-abi). Check the instruction set
(ISA), reject raw images in world plans and match imports to plan slots
in order. Function imports require a code entry and an ordinal. Other
kinds use [sentinel targets](plan.md#the-sim-section-in-order).

1. **Place all images.** Reserve page-aligned extents, commit them with
   read and write permission, and copy text and constants. Every export
   now has an address, even if its image comes after the importing image.
2. **Bind and seal.** For each entry, fill its slots, then apply the
   [final permissions](#3-mapped-layout). On Windows, flush the instruction
   cache and register unwind data.

For a function import, check the target interface and the export signature
before writing its address. A signature alone can match pointers to
incompatible data layouts. For a platform import, select the thunk for
the current OS. For cells and `split`, see the [ABI](abi.md#7-the-data-import-cell).

No mapped code may run until sealing succeeds for the entire plan.
Roll back the entire mapping on failure. On success, the mapping retains
the plan and image views until retirement.

## 6. Loader errors

`PKM20` means plan or image bytes could not be verified or obtained. `PKM21` covers invalid plans and slot or
ordinal mismatches. `PKM22` and `PKM23` distinguish interface and signature mismatches. `PKM24` rejects a raw image
in a world plan. Status 100 means OS allocation, protection or registration failed, or the store refused a read.
Status 101 means the code pool could not supply an extent (`BUD04`).

## 7. Retirement

The node must wait for GPU work that uses the plan to finish before
retiring it. [Worker epochs](abi.md#6-gates-and-retirement-epochs)
determine when the stub can safely reclaim the mapping.

After the workers have passed the plan's epoch, delete registered
unwind rows with `RtlDeleteFunctionTable` on Windows. Decommit and
return the extents to the code pool, release the cell storage and drop
the object views. Never use `MEM_RELEASE` on a subrange of the reserved
pool.
