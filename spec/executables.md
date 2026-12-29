# Executables

The OS loads the launcher and the host. The host maps [PKM images](image.md).

## 1. The image

The ELF and PE
writers take the same [image](../src/compiler/executables.puck).
Map code RX, constants R and zeroed data RW. Entry is a byte offset in code.
The code of a function ends with the tables of its [jumps](pir.md#312-one-of-many-ways), at a multiple of 4 behind up to
three `int3`, which are read and never run. They are part of its size, of its symbol and of its stretch for unwinding.
They hold distances within the function, so neither format has a relocation for them.
Fixups hold a signed 32-bit distance from the end of the instruction to code,
constants, data or an import slot. The image must stay below `2^31 − 1 − 4096` bytes.

Bind one 8-byte slot per distinct import before entry. Library, symbol and
optional version use printable ASCII without spaces. PE ignores library name case
and versions. ELF requires one library and version per symbol.

List functions in code order with offsets, sizes, names and their call frames of DWARF:
where the frame changes, how far above `rsp` or `rbp` that of the caller begins, and
where each saved register lies. A function without such a place leaves `rsp` alone.
Code behind a jump can have another number of the frame's steps than code in front of it. For Windows list the
[stretches](../src/compiler/unwinding.puck) with a frame too, with their unwind data.
Unwinding stops at the entry.
For x86-64 the compiler [reads both tables back](../src/compiler/unwound.puck) for every instruction
that some way through a function leads to and refuses one whose tables name another frame than stands there.

## 2. ELF64 (x86-64 Linux)

Use `ET_DYN` with equal file offsets and virtual addresses.

| Property | Encoding |
|---|---|
| Interpreter and libraries | `PT_INTERP` `/lib64/ld-linux-x86-64.so.2`; one `DT_NEEDED` per library in import order |
| Imports and versions | `.dynsym` undefined globals, one `.got` slot each with `R_X86_64_GLOB_DAT` in `.rela.dyn`, when versioned, `.gnu.version` (`DT_VERSYM`) and `.gnu.version_r` (`DT_VERNEED`) |
| Binding and debugger | `DT_BIND_NOW`, `DT_FLAGS` `BIND_NOW`, `DT_FLAGS_1` `NOW PIE`; `DT_DEBUG` for `ld.so` |
| Segments and protections | `PT_LOAD` R (headers, link/unwind tables, `.rodata`), RX (`.text`), RW (`.dynamic`, `.got`, then `.data` on its own page); `PT_GNU_RELRO` ending on the page boundary before `.data`; `PT_GNU_STACK` RW |
| Symbols and call frames | `.symtab`, `.strtab`, `.shstrtab`; `.eh_frame` (one CIE `CFA = rsp + 8` and one FDE per function) and sorted `.eh_frame_hdr` via `PT_GNU_EH_FRAME` |

Number distinct (library, version) pairs from 2 in first-use order. Indices 0 and 1 mean local and global.
End RELRO exactly on a page boundary because glibc rounds down. The CIE puts the return address at CFA − 8.
Describe each change of the frame with the place of each saved register, and mark the entry's return address undefined (DWARF `rsp` 7, `rbp` 6, `rip` 16).

## 3. PE32+ (Windows)

Subsystem 2 selects Windows GUI and 3 selects the console.

| Property | Encoding |
|---|---|
| Header | `e_lfanew = 0x40`, AMD64, `EXECUTABLE_IMAGE`, `LARGE_ADDRESS_AWARE`. Zero timestamp and checksum. Base `0x140000000`, no `.reloc`. Set `DYNAMIC_BASE`, `HIGH_ENTROPY_VA`, `NX_COMPAT` and `TERMINAL_SERVER_AWARE` |
| Sections | `.text` RX, `.rdata` R, `.data` RW, `.pdata` and `.xdata` R, `.rsrc` R. Omit empty sections. Align pages to 4 KiB and file offsets to 512 bytes |
| Imports | In `.rdata` after constants, place the 8-aligned IAT (directory 12), lookup tables, descriptors (1), hint/name entries and library names. Keep library order by first use |
| Unwind | `.pdata` (directory 3) and version-1 `.xdata` without handlers. A stretch with the whole frame that does not make it is chained to the one that does (`UNW_FLAG_CHAININFO`), so that Windows takes no jump between them for the end of a function |
| Optional identity | `.rsrc` (directory 2), 8-aligned, US English 1033. Sort by ID so Windows can binary search. `RT_VERSION` 1 precedes `RT_MANIFEST` 1 |

Use matching file and product versions in `VS_VERSION_INFO` and the `040904B0`
strings. The UTF-8 manifest names `{company}.{product}.{file stem}`, replacing
each non-ASCII-alphanumeric in a part with `-`. Set `win32`, `amd64`, `asInvoker`
and `uiAccess=false`. Put `windowsSettings` in `asm.v3` and give `PerMonitorV2`
and `longPathAware` their own settings namespace. Windows ignores misplaced settings.

Stamp only a file that reproduces byte for byte from its sections, entry and
identity. For a signed file exclude the certificate and allow changes to the
checksum and directory 4. Restamping strips the signature.

## 4. A program that stops itself

A program for x86-64 that stops at a `fault`, past a `bound` or past a `depth` writes `fault: ` and the
[words of the stop](../src/std/contracts/stopwords.puck) on one line to standard error and ends with code 70. The words
say the module, the function and the number of the loop, or the cycle of calls. They name no line of a source.

`puckc link` puts the handler in front of `entry`: [for Windows](../src/system/win/stops.puck) a vectored exception
handler, [for Linux](../src/system/linux/stops.puck) one of `SIGILL`. Any other exception or illegal instruction goes on
as without it. Every program for x86-64 that `puckc link` makes has it, whatever modules it is made of. So a program
cannot have another module called `Stops` or `StopWords`: that one is refused.

The host and `puckc` [hear faults themselves](../src/host/faults.puck) as well, and are asked first: the vectored handler
of Windows is added in front, and the action of Linux is added later and calls the one that was there for what is not its
own. A stop in a world's protected call is the host's: it ends that call, is told as a fault of the world, and the program
goes on and writes no line of its own. A stop anywhere else passes on to the handler above. A stop in the host's own code
inside a world's tick, which nothing can go on from, is told by the host, once, and ends with code 70 too.

A program for Windows without an error handle writes nothing, and the code alone tells.
