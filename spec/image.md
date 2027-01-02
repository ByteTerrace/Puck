# Image

PKM holds code for the host to map.
The OS loads the launcher and host as [executables](executables.md).

## 1. What an image is

An image contains machine code and constants. Its [interface](plan.md#1-products-and-their-keys)
and [shaders](frame.md) are separate products.

## 2. Layout of the file

The file uses [fixed records](README.md#conventions) without strings.

```
off  size  field
0    8     magic 50 55 43 4B 50 4B 4D 02 ("PUCKPKM", version 2)
8    4     header size = 96
12   4     flags: 1 when an entry has effect node, plus 2 when the code is for ARM64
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

Import `i` owns the slot at `binding RVA + 8i`. Each record holds
`D interface, D signature, u32 kind, u32 word0, u32 word1, u32 0`.
The compiler emits these kinds in order.

| Kind | Interface and [signature](abi.md#4-signatures-and-their-hashes) | Words |
|---|---|---|
| 1 function | Target interface and function signature | Ordinal, zero |
| 3 platform | Zero and a nonzero `c` signature | System V and Win64 thunk RVAs, distinct and 16-aligned inside text |
| 4 [split](abi.md#8-a-loop-on-several-cores) | Zero and the host's `split` signature | Both zero |
| 2 [cell](abi.md#7-the-data-import-cell) | Both zero | Both zero |

An export holds `u32 ordinal, u32 kind = 1, u32 offset, u32 size, D signature`.
Ordinals count from zero. Each nonempty range starts on a 16-byte boundary
and fits in text.

Windows registers sorted, disjoint `RUNTIME_FUNCTION` rows
`{u32 begin, u32 end, u32 unwind_info}` for the stretches of code with a
[frame](executables.md#1-the-image). A chained `UNWIND_INFO` holds RVAs too.
Require `begin < end ≤ text size`. Rows and version-1 `UNWIND_INFO`
are 4-aligned in const with at least four bytes per unwind header. Code for
ARM64 has the rows `{u32 begin, u32 unwind_data}` of Windows on ARM64, where
the data names a place in const or, with one of its two lowest bits set, says
all itself.
The host checks the rows and that each header has this room. What a header
says is for the compiler to check, which reads the tables back.
Linux uses frame pointers.

When decoding an image, `host.map` returns the [host's](../src/host/pkm.puck)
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

The [host](../src/host/pkm.puck) checks header fields as it
reads them, so `PKM03` can precede a later short read. It checks the
exact signature of `split` when binding (`PKM23`).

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

The node names a [code table](plan.md#the-code-table), and that names the plan. Verify both digests, and choose
[one image per entry](abi.md#1-the-puck-abi).
Check ISA, reject world images with a node entry and match each import to a slot in order.
Functions require a code entry and ordinal. Other kinds use the
[sentinel targets](plan.md#the-code-table).

1. Reserve page-aligned extents. Commit RW and copy text and constants.
2. Check interface and signature before binding a function to its export
   address. Identical pointer signatures can hide incompatible layouts.
   Bind cells, platform thunks and `split` as specified above.
3. Apply §3 protections. On Windows flush the instruction cache and register
   unwind data. Roll back the entire mapping on failure. Nothing may run
   before sealing completes.

## 6. What the host refuses

`PKM20` means that the bytes of a plan, a code table or an image could not be verified or obtained. `PKM21` covers
invalid plans, a code table for another plan or processor, and slot or ordinal mismatches. `PKM22` and `PKM23` distinguish interface and signature mismatches. `PKM24` rejects an image with a node entry
in a world plan. Status 100 means OS allocation, protection or registration failed, or the store refused a read.
Status 101 means the code pool could not supply an extent, or the system refused to commit it (`BUD04`).

## 7. Retirement

The node waits out GPU use before retiring the plan. Once workers have passed its epoch (`abi.md` §6), delete
registered unwind rows (`RtlDeleteFunctionTable`), decommit and return the extents, release cell storage and
drop object views. Never `MEM_RELEASE` a subrange of the reserved pool.
