# Image

PKM is the container for every module's code (choice 12): the header, sections, imports by interface hash and ordinal,
exports, binding pages, alignment, the two-phase map (assign bases, then seal bindings), what the stub refuses, unwind
registration and deletion, and retirement. PE32+ and ELF64 are only for the stub, which the OS must start. One image
serves Windows and Linux, because the Puck ABI is the same on both (`spec/abi.md`). The reader and writer are
`bootstrap/Formats/Pkm.cs`.

## 1. What an image is

A module compiles to an **image** (its x86-64 code and constants, this file) and an **interface** (types, signatures,
effects, costs: the compiler's own product, `spec/plan.md` §1). An image is named by the SHA-256 of its exact bytes,
which are the **pre-link** bytes: no address is ever written into them, so the same image serves every plan, machine
and OS that uses it. GPU code is not in images: each shader is its own SPIR-V product (`spec/frame.md`).

## 2. Layout of the file

Little-endian. Strings appear nowhere: the stub reads fixed records only.

```
off  size  field
0    8     magic 50 55 43 4B 50 4B 4D 01 ("PUCKPKM", version 1)
8    4     header size = 128
12   4     flags = 0
16   4     isa = 1: x86-64-v3 with the Puck ABI (spec/abi.md §1); an image is per instruction set, never per OS
20   4     page = 4096
24   32    interface hash of the module's interface product
56   32    build_key that produced it (spec/plan.md §1)
88   4     text size, bytes (text is at RVA 0)
92   4     const RVA = round(text size, 4096)
96   4     const size, bytes
100  4     binding RVA = const RVA + round(const size, 4096)
104  4     import count m (one binding slot each)
108  4     export count n
112  4     unwind RVA: the first RUNTIME_FUNCTION row, inside const (0 when the count is 0)
116  4     unwind count
120  8     zero
128        m import records, 80 bytes each
           n export records, 48 bytes each
           zero padding to a multiple of 16
           text bytes (text size), zero padding to a multiple of 16
           const bytes (const size); the file ends here
```

**Import record** (80 bytes): `interface[32]`, `signature[32]` (`spec/abi.md` §4), `u32 kind`, `u32 ordinal`, 8 zero
bytes. Kind 1 is a **function**: the slot will hold the address of export `ordinal` of a module whose interface hash is
`interface`, whose signature hash must equal `signature`. Kind 2 is a **data cell** (`spec/abi.md` §7): interface,
signature and ordinal are zero, and the slot will hold the address of a stub-owned 64-byte cell. Import `i` owns slot
`i`, at `binding RVA + 8i`.

**Export record** (48 bytes): `u32 ordinal` (equal to its index: ordinals are dense from 0, in the interface's order),
`u32 kind = 1` (function; any other kind is `PKM03`), `u32 offset` (its RVA in text, a multiple of 16), `u32 size` (its
bytes, at least 1, `offset + size ≤ text size`), `signature[32]`.

**Unwind rows** start at the unwind RVA, which is 4-aligned and inside const, and are Windows x64 `RUNTIME_FUNCTION` records, `{u32 begin, u32 end, u32 unwind info}`, RVAs relative to
the mapped base, sorted by `begin`, non-overlapping, each `begin < end ≤ text size`, each unwind-info RVA inside const
and 4-aligned, the `UNWIND_INFO` it names in Microsoft's version-1 format. Every function that is not a leaf has one, so
ETW and crash dumps walk through our frames. On Linux the stub registers nothing (frame pointers serve `perf`).

**Check order.** A reader checks, and refuses at the first failure: the magic (fewer than eight bytes is `PKM01`,
eight wrong bytes is `PKM02`); the header's fields in offset order; the
derived RVAs; the extent (`PKM12`, before any table is read); whether both tables fit in the remaining file
(`PKM01`); each
import record; each export record; the padding before text; text; the padding before const; const; trailing bytes; the
unwind rows.

## 3. Mapped layout

| RVA | Section | Protection once sealed |
|---|---|---|
| `[0, round(text size, 4096))` | text, zero-filled to the page | RX |
| `[const RVA, binding RVA)` | const, zero-filled to the page | R |
| `[binding RVA, binding RVA + round(8m, 4096))` | the binding slots, one `u64` each | R |

Compute all derived RVAs, table lengths and the **extent** `binding RVA + round(8m, 4096)` in u64, rounding up
without wrapping. The extent must stay below 2^31 − 4096 so every `rip`-relative reference
reaches (`PKM12`). Code reaches its own const and its slots `rip`-relative, and calls another module as
`call [rip + slot]`: there are no relocations, so mapping never patches text or const. No page is ever writable and
executable at once.

## 4. Mapped bindings

A **mapped binding** is one copy of an image's text and const with one sealed binding page. A plan's code table
(`spec/plan.md` §3) lists its mapped bindings, each an image and, for each import slot, the mapped binding and export
ordinal it calls (or a data cell). Two instances of one image share a mapped binding only when the composer gave them
the same entry; distinct bindings of one image are distinct copies, each charged to the code pool (`spec/budget.md`).

## 5. The two-phase map (`host.map`)

`map(plan)` is the only door to executable memory. The plan's bytes and every image it names must already be in the
local store, verified against the hashes a verified manifest lists (`spec/release.md`).

1. **Check.** Read the plan (`spec/plan.md`) and, for each code entry, the image of the node's ISA; refuse anything
   below. Each entry has exactly one slot per import of its image, in import order; a function import's slot names a
   code entry and the same ordinal as the import, a data-cell import's slot is the cell (`0xFFFFFFFF`, ordinal 0); any
   other pairing is `PKM21`.
2. **Assign bases.** For each code-table entry in order, take `extent` bytes, page-aligned, from the image pool (one
   region reserved at node start near the stub, `spec/budget.md` §5); commit them RW; copy text and const in. Every
   entry now has a base, so every export's address is known.
3. **Seal bindings.** For each entry, write each slot: a function slot gets `target base + export offset`, after
   checking that the target image's interface hash equals the import's, that the ordinal exists, and that the export's
   signature hash equals the import's; a data-cell slot gets a fresh zeroed cell. Then protect text RX, const and
   slots R, call `FlushInstructionCache` (Windows), and register the unwind rows with `RtlAddFunctionTable(rows,
   count, base)` (Windows).
4. A failure anywhere unmaps everything this call mapped: nothing of the plan ever ran, and the old plan is untouched.

## 6. What the stub refuses

Every `PKM` code below, plus: bytes whose SHA-256 is not the name the plan gives (`PKM20`); a slot whose target is
missing or out of range (`PKM21`), of another interface (`PKM22`), or of another signature (`PKM23`). A plan whose code
does not fit the image pool is refused at prepare by admission (`BUD04`, `spec/budget.md` §5), before `map` is called.

## 7. Retirement

A plan's mapped bindings are retired by `host.unmap` and unmapped when all three hold: no live plan names them; every
stub-created thread has been quiescent since the `unmap` call (`spec/abi.md` §6); and the node has seen the GPU timeline
pass the last frame that used the plan (it calls `unmap` only then). Unmapping deletes the unwind rows
(`RtlDeleteFunctionTable`) first, then makes the pages RW, zeroes them and returns them to the image pool (interior
`MEM_RELEASE` of a pool fails on Windows, so pages are decommitted or reused, never released). State holds no code
address, so nothing dangles.

## 8. Linked ahead of time (a door)

Where the HostTable lacks the 'maps code' capability (`spec/abi.md` §5; retail consoles), the publisher links a plan's
mapped bindings ahead of time into the one platform executable, with the same semantics: each code-table entry's text
and const at a fixed base, its slots sealed at link time, the plan's hash and its entries' image hashes recorded in a
table the stub's `map` reads instead of copying bytes. What stays hot there is what is data: a plan switch among plans
whose code is linked in, every migration the composer derives (its ops are data, `spec/plan.md` §6), frame programs and
shaders (GPU code is data to the CPU), present fields, budgets, and constants the code reads from a plan-supplied block.
New CPU code (a changed tick) needs a new executable. v1 builds none of this.

## Refusals

| Code | Text |
|---|---|
| `PKM01` | `image ends inside {field}; the bytes are truncated: fetch the image again by hash` |
| `PKM02` | `magic is not PUCKPKM version 1; this is not a PKM image, or it is from a newer compiler` |
| `PKM03` | `header {field} is {value} but must be {expected}; rebuild the image with the current compiler` (an image for another ISA says so here) |
| `PKM04` | `{rva} is {value} but the layout gives {expected}: const starts at the page after text and binding at the page after const; rebuild the image` |
| `PKM05` | `export {i} has ordinal {ordinal}; ordinals are dense from 0 in the interface's order, so renumber them` |
| `PKM06` | `export {i} at offset {offset} (size {size}) is not a 16-aligned function inside text; rebuild the image` |
| `PKM07` | `import {i} has kind {kind}; kinds are 1 (function) and 2 (data cell)` |
| `PKM08` | `data-cell import {i} has a non-zero interface, signature or ordinal; a data cell names nothing, so zero them` |
| `PKM09` | `unwind row {i} is out of order, overlaps, leaves text or names unwind info outside const; rebuild the image` |
| `PKM10` | `{what} is not zero; padding and reserved bytes are always zero` |
| `PKM11` | `the image has {n} bytes after its const section; nothing follows const, so remove them` |
| `PKM12` | `the image's mapped extent {extent} is not below 2^31 - 4096, so rip-relative references would not reach; split the module` |
| `PKM20` | `the bytes of {name} hash to {actual}; they were not verified against the name the plan gives, so fetch them again` |
| `PKM21` | `slot {slot} of code entry {entry} names {target}, which is not in the plan or has no export {ordinal}; recompose the plan` |
| `PKM22` | `slot {slot} of code entry {entry} imports interface {want} but its target has interface {got}; recompose against the locked interface` |
| `PKM23` | `slot {slot} of code entry {entry} expects signature {want} but export {ordinal} has {got}; recompile the importer against the interface` |
| `PKM25` | `this platform cannot make code executable at run time, and plan {plan} was not linked into the executable; link it ahead of time or ship a new executable` |

The stub's executable writers (`spec/release.md` §5, `bootstrap/Executables`) refuse a malformed `ExecutableImage` before
they write a byte: the ELF writer's codes from `EXE01`, the PE writer's from `EXE40`.

| Code | Text |
|---|---|
| `EXE40` | `the image is for {platform}, and the PE writer writes Windows and UEFI executables; write a Linux image with the ELF writer` |
| `EXE41` | `subsystem {n} is not Windows GUI (2), Windows console (3) or EFI application (10); choose one of them` |
| `EXE42` | `the text is empty; an executable needs the code its entry runs` |
| `EXE43` | `the entry at text offset {offset} is not inside the text of {size} bytes; point the entry at code` |
| `EXE44` | `fixup {i}'s displacement at text offset {at} (next instruction {next}) is not four bytes inside the text …; place the fixup on the instruction's disp32`, or `fixup {i} at text offset {at} overlaps fixup {j} at {at}; give each displacement one fixup` |
| `EXE45` | `fixup {i} targets offset {offset} of {section} ({size} bytes); point it inside its section` (an import target is 8 times an import's index) |
| `EXE46` | `import {i} '{library}!{symbol}' needs a library and a symbol of 1 to 255 printable ASCII characters …`, or `… repeats an earlier import; import each function once and share its slot` |
| `EXE47` | `unwind entry {i} covers [{begin}, {end}), which is not a non-empty range inside the text … after the previous entry; sort the entries and keep them disjoint` |
| `EXE48` | `unwind entry {i}'s UNWIND_INFO ({n} bytes) is not version 1 with no handler or chained entry and exactly its {codes} unwind codes, padded to an even count; write Microsoft's x64 UNWIND_INFO` |
| `EXE49` | `an EFI application imports {n} functions, but UEFI loads no import table; reach the firmware through the system table its entry receives` |

## Vectors

`spec/vectors/image/`: `hello` (one export, `run`, which logs "hello, puck" through `host.log` and returns 0: slice step
1's image), `answer` (a leaf returning 42, no unwind rows) and `caller` (imports `answer` and returns its result plus 1000 through
`call [rip + slot]` and a const). Both non-leaves have unwind rows. All three have real x86-64 code a mapper can run. Refusals cover each
of `PKM01`–`PKM12`. Law `image/bindings` seals plan/two-bindings against its images (`Binding.Check`) and refuses a
wrong ordinal (`PKM21`), interface (`PKM22`) and signature (`PKM23`). The PE writer's laws build their image by hand:
`pe/run-hello` runs it on Windows, `pe/headers` and `pe/headers-efi` read the headers back, `pe/refusals` covers
`EXE40`–`EXE49`, and `pe/defender` checks Defender's events for the emitted files.
