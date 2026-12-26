# Executables

The operating system loads the selector and the stub from native executables.
Linux uses ELF64 and Windows uses PE32+. Both formats describe how to place
code and data in memory, resolve library calls and recover a caller's stack
frame. The stub then loads the node and worlds from [PKM images](image.md).

## 1. The image

The [ELF](../src/compiler/elf.puck) and [PE](../src/compiler/pe.puck)
writers take the same [program image](../src/compiler/executables.puck).
Map code with read and execute permission (RX), constants read-only (R) and
zero-initialized data with read and write permission (RW). The entry point
is a byte offset into the code.

### Addressing and imports

A **fixup** marks a field in an instruction where the writer must insert a
signed 32-bit displacement. Subtract the address immediately after the
instruction from the target address in code, constants, data or an import
slot. For example, a slot at `0x3000` reached from an instruction ending
just before `0x1010` needs the displacement `0x1ff0`. Moving both by the
same amount leaves the displacement unchanged. To keep targets in reach,
the image must stay below `2^31 − 1 − 4096` bytes.

The loader must fill one 8-byte slot per distinct import before execution
begins. Library names, symbols and optional versions use printable ASCII
without spaces. PE matches library names case-insensitively, matches symbol
names exactly and ignores versions. On ELF, each symbol must refer to a
single library and version.

### Stack unwinding

Unwinding reconstructs the caller's registers and stack pointer at a given
instruction. List functions in code order with their offsets, sizes, names
and DWARF call frame information. Record each change to the frame, including
the offset from `rsp` or `rbp` to the caller's frame boundary and the
location of each saved register. A function with no such changes leaves
`rsp` alone. Unwinding stops at the entry point.

A [frame](../src/compiler/frames.puck) can cover only part of a function.
For example, a fast path can return without setting up the frame needed
by a slower path. Two instructions on opposite sides of a jump can
therefore have different frame layouts. Windows also needs
[unwind data](../src/compiler/unwinding.puck) for each contiguous
instruction range with a frame.

The compiler [reads both tables back](../src/compiler/unwound.puck) for every instruction
of a function and refuses one whose tables name another frame than stands there.

## 2. ELF64 (x86-64 Linux)

Use `ET_DYN` with equal file offsets and virtual addresses. The dynamic
loader resolves library references in the global offset table (`.got`)
at startup. It then removes write permission from the pages covered
by `PT_GNU_RELRO`, leaving the program's writable `.data` on separate pages.

| Property | Encoding |
|---|---|
| Interpreter and libraries | `PT_INTERP` `/lib64/ld-linux-x86-64.so.2`; one `DT_NEEDED` per library in import order |
| Imports and versions | `.dynsym` undefined globals, one `.got` slot each with `R_X86_64_GLOB_DAT` in `.rela.dyn`, when versioned, `.gnu.version` (`DT_VERSYM`) and `.gnu.version_r` (`DT_VERNEED`) |
| Binding and debugger | `DT_BIND_NOW`, `DT_FLAGS` `BIND_NOW`, `DT_FLAGS_1` `NOW PIE`; `DT_DEBUG` for `ld.so` |
| Segments and protections | `PT_LOAD` R (headers, link/unwind tables, `.rodata`), RX (`.text`), RW (`.dynamic`, `.got`, then `.data` on its own page); `PT_GNU_RELRO` ending on the page boundary before `.data`; `PT_GNU_STACK` RW |
| Symbols and call frames | `.symtab`, `.strtab`, `.shstrtab`; `.eh_frame` (one CIE `CFA = rsp + 8` and one FDE per function) and sorted `.eh_frame_hdr` via `PT_GNU_EH_FRAME` |

Number distinct (library, version) pairs from 2 in first-use order.
Indices 0 and 1 mean local and global. End RELRO exactly on a page
boundary because glibc rounds the end address down.

The common information entry (CIE) sets the initial canonical frame
address (CFA) to `rsp + 8` and puts the return address at CFA − 8.
Each function's frame description entry (FDE) describes changes to
the frame and the locations of saved registers. Mark the entry point's
return address undefined. The DWARF register numbers for `rsp`, `rbp`
and `rip` are 7, 6 and 16 respectively.

## 3. PE32+ (Windows)

Subsystem 2 selects the Windows GUI and 3 selects the console. The
import address table (IAT) holds the addresses the loader resolves.
Directory numbers below refer to the PE data directories.

| Property | Encoding |
|---|---|
| Header | `e_lfanew = 0x40`, AMD64, `EXECUTABLE_IMAGE`, `LARGE_ADDRESS_AWARE`. Zero timestamp and checksum. Base `0x140000000`, no `.reloc`. Set `DYNAMIC_BASE`, `HIGH_ENTROPY_VA`, `NX_COMPAT` and `TERMINAL_SERVER_AWARE` |
| Sections | `.text` RX, `.rdata` R, `.data` RW, `.pdata` and `.xdata` R, `.rsrc` R. Omit empty sections. Align pages to 4 KiB and file offsets to 512 bytes |
| Imports | In `.rdata` after constants, place the 8-aligned IAT (directory 12), lookup tables, descriptors (1), hint/name entries and library names. Keep library order by first use |
| Unwind | `.pdata` (directory 3) and version-1 `.xdata` without handlers. If a range uses a complete frame set up elsewhere, chain its unwind record to the range that created the frame (`UNW_FLAG_CHAININFO`). This prevents Windows from interpreting a jump between ranges as a function exit. |
| Optional identity | `.rsrc` (directory 2), 8-aligned, US English 1033. Sort by ID so Windows can binary search. `RT_VERSION` 1 precedes `RT_MANIFEST` 1 |

### Identity and restamping

Use matching file and product versions in `VS_VERSION_INFO` and the
`040904B0` strings. The UTF-8 manifest names
`{company}.{product}.{file stem}`. Replace each character in a component
outside ASCII letters and digits with `-`. Set `win32`, `amd64`,
`asInvoker` and `uiAccess=false`. Put `windowsSettings` in `asm.v3`.
Declare the settings namespace on each of the `dpiAwareness` (value
`PerMonitorV2`) and `longPathAware` elements. Windows ignores misplaced
settings.

Stamp only a file that reproduces byte for byte from its sections, entry and
identity. For a signed file exclude the certificate and allow changes to the
checksum and directory 4. Restamping strips the signature.
