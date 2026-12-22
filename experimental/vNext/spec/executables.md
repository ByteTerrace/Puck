# Executables

The OS starts the selector and stub. The compiler makes their files with code that is written in Puck:
[Elf](../src/compiler/elf.puck) and [Pe](../src/compiler/pe.puck) write one model of a program,
[Executables](../src/compiler/executables.puck), as a file for Linux or for Windows.
[Front.Executables.cs](../bootstrap/Compiler/Front/Front.Executables.cs) hands them the program and takes the file.

## 1. The image

- **Code, constants, data:** three sections mapped RX, R and RW; no section is ever writable and executable. The data
  is a length: it is zero when the program starts.
- **Imports:** a library, a symbol and a version for each function of the system, which may repeat. Each different one
  gets one 8-byte slot (IAT on PE, GOT on ELF) that the OS loader binds before entry. The version names an ELF symbol
  version such as `GLIBC_2.34` and is ignored on PE. Windows ignores the case of a library's name.
- **Fixups:** code holds no absolute addresses; each fixup writes the signed distance in 32 bits from the end of its
  instruction (`next`) to a byte of the code, the constants or the data, or to the slot of an import.
- **Entry:** byte offset of the entry point in the code.
- **Functions:** sorted by place, each with its offset, size and name, its `UNWIND_INFO` for Windows and the offsets of
  its returns after restoring `rbp`. A function with unwind data begins with `push rbp; mov rbp, rsp`. One without
  never changes `rsp`. Unwinding stops at the entry.
- **Identity (optional, PE):** product, company, description, file name, version and its text; ignored on ELF.

Each writer binds the imports, lays out the sections by their lengths, takes room for the whole file once and writes
every part where it belongs.

## 2. ELF64 (x86-64 Linux)

An `ET_DYN` position-independent executable with file offsets equal to virtual addresses:

| Property | Encoding |
|---|---|
| Interpreter and libraries | `PT_INTERP` `/lib64/ld-linux-x86-64.so.2`; one `DT_NEEDED` per library in import order |
| Imports and versions | `.dynsym` undefined globals, one `.got` slot each with `R_X86_64_GLOB_DAT` in `.rela.dyn`, when versioned, `.gnu.version` (`DT_VERSYM`) and `.gnu.version_r` (`DT_VERNEED`) |
| Binding and debugger | `DT_BIND_NOW`, `DT_FLAGS` `BIND_NOW`, `DT_FLAGS_1` `NOW PIE`; `DT_DEBUG` for `ld.so` |
| Segments and protections | `PT_LOAD` R (headers, link/unwind tables, `.rodata`), RX (`.text`), RW (`.dynamic`, `.got`, then `.data` on its own page); `PT_GNU_RELRO` ending on the page boundary before `.data`; `PT_GNU_STACK` RW |
| Symbols and call frames | `.symtab`, `.strtab`, `.shstrtab`; `.eh_frame` (one CIE `CFA = rsp + 8` and one FDE per function) and sorted `.eh_frame_hdr` via `PT_GNU_EH_FRAME` |

Number distinct (library, version) pairs from 2 in first-use order. Indices 0 and 1 mean local and global.
End RELRO exactly on a page boundary because glibc rounds down. The CIE puts the return address at CFA − 8.
Describe each `rbp` prologue and epilogue and mark the entry's return address undefined (DWARF `rsp` 7, `rbp` 6, `rip` 16).

## 3. PE32+ (Windows)

Subsystem 2 selects Windows GUI and 3 selects the console.

| Property | Encoding |
|---|---|
| Headers and base | DOS header (`e_lfanew = 0x40`), COFF header (AMD64, `EXECUTABLE_IMAGE`, `LARGE_ADDRESS_AWARE`) and PE32+ optional header with zero timestamp and checksum; preferred base `0x140000000`, no `.reloc`, `DYNAMIC_BASE`, `HIGH_ENTROPY_VA`, `NX_COMPAT` and `TERMINAL_SERVER_AWARE` |
| Sections | `.text` RX, `.rdata` R (read-only data then imports), `.data` RW, `.pdata`/`.xdata` R, `.rsrc` R; 4 KiB pages, 512-byte file alignment, empty sections omitted |
| Imports and unwind | per library in first-use order: 8-aligned IAT after read-only data in `.rdata` (directory 12), lookup table, descriptors (directory 1), hint/name entries and library names; `.pdata` (directory 3) and version-1 `.xdata` without handlers or chaining |
| Resources (`.rsrc`) | present when the identity is given (directory 2, ascending IDs, 8-aligned, US English 1033): `RT_VERSION` 1 (`VS_VERSION_INFO`, `040904B0` strings) and `RT_MANIFEST` 1 (`PerMonitorV2`, `longPathAware`, `asInvoker`, Windows 11, `windowsSettings` in `asm.v3` with per-element settings namespace) |

The UTF-8 manifest names `{company}.{product}.{file stem}` (replace non-ASCII-alphanumerics in each part with
`-`), type `win32`, architecture `amd64`, version as supplied and `uiAccess=false`. Windows ignores settings
under the wrong XML namespace. The fixed version uses the same four numbers for file and product, no flags or
date, `VOS_NT_WINDOWS32` and `VFT_APP`. Supply matching translation and strings for company, description, file
version, internal name (stem), original filename, product and product version.

`puckc link --platform windows --product {name} --company {name} --version {a.b.c.d}` takes the output filename,
defaults the description to the product and uses the numeric version for both strings unless `--description` or
`--version-text` overrides them.

`Pe.stamp` makes such a file once more, without its Authenticode signature and with another version if one is given. It
takes only the writer's own form: it makes the file again from its sections, entry and identity, and every byte must
come out the same, except the checksum and directory 4 of a signed file.

## Refusals

| Code | What it refuses |
|---|---|
| `EXE01` | A fixup or an entry outside its section. The compiler is wrong, not the program. |
| `EXE03` | An import whose library, symbol or version is no name of printable ASCII characters without spaces |
| `EXE04` | On Linux, a symbol from two libraries or in two versions, because the loader binds a name once |
| `EXE09` | A program that needs more than `2^31 − 1 − 4096` bytes of memory |
| `EXE50` | Identity texts other than 1–128 characters without controls, surrogates or outer whitespace; a version other than four numbers in 0–65535 |
