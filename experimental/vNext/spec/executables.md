# Executables

The OS starts the selector and stub. `bootstrap/Executables/ElfWriter.cs` and `PeWriter.cs` produce their files
directly from the compiler's `ExecutableImage` record.

## 1. The image

- **Code, read-only data, data:** three byte sections mapped RX, R and RW; no section is ever writable and executable.
- **Imports:** `(library, symbol, version)` entries, each occupying one 8-byte slot (IAT on PE, GOT on ELF) bound by the
  OS loader before entry (`version` names an ELF symbol version such as `GLIBC_2.34` and is ignored on PE).
- **Fixups:** code holds no absolute addresses; each fixup patches a RIP-relative `disp32` at `At` to
  `address(target) + TargetOffset - address(code + NextInstruction)` (`TargetOffset = 8 × index` for imports).
- **Entry:** byte offset of the entry point in `code`.
- **Unwind (PE):** Windows x64 `RUNTIME_FUNCTION` rows and version-1 `UNWIND_INFO`.
- **Symbols (optional, ELF).** Each function gives a name, code offset, size, frame kind and epilogues.
  An `rbp` frame begins with `push rbp; mov rbp, rsp` and lists function-relative offsets of returns after restoring
  `rbp`. A `leaf` never changes `rsp`. Unwinding stops at `entry`.
- **Identity (optional, PE):** release product, company, version, description and file name; ignored on ELF.

## 2. ELF64 (x86-64 Linux)

An `ET_DYN` position-independent executable with file offsets equal to virtual addresses:

| Property | Encoding |
|---|---|
| Interpreter and libraries | `PT_INTERP` `/lib64/ld-linux-x86-64.so.2`; one `DT_NEEDED` per library in import order |
| Imports and versions | `.dynsym` undefined globals, one `.got` slot each with `R_X86_64_GLOB_DAT` in `.rela.dyn`, when versioned, `.gnu.version` (`DT_VERSYM`) and `.gnu.version_r` (`DT_VERNEED`) |
| Binding and debugger | `DT_BIND_NOW`, `DT_FLAGS` `BIND_NOW`, `DT_FLAGS_1` `NOW PIE`; `DT_DEBUG` for `ld.so` |
| Segments and protections | `PT_LOAD` R (headers, link/unwind tables, `.rodata`), RX (`.text`), RW (`.dynamic`, `.got`, then `.data` on its own page); `PT_GNU_RELRO` ending on the page boundary before `.data`; `PT_GNU_STACK` RW |
| Symbols and call frames | `.symtab`, `.strtab`, `.shstrtab`; `.eh_frame` (one CIE `CFA = rsp + 8` and one FDE per symbol) and sorted `.eh_frame_hdr` via `PT_GNU_EH_FRAME` |

Number distinct (library, version) pairs from 2 in first-use order. Indices 0 and 1 mean local and global.
End RELRO exactly on a page boundary because glibc rounds down. The CIE puts the return address at CFA − 8.
Describe each `rbp` prologue and epilogue and mark the entry's return address undefined (DWARF `rsp` 7, `rbp` 6, `rip` 16).

## 3. PE32+ (Windows and UEFI)

Subsystems: `2` Windows GUI (`stub win`), `3` console (tools), and `10` EFI application (Open: UEFI loading of a PE
without `.reloc` away from its preferred base is unverified).

| Property | Encoding |
|---|---|
| Headers and base | DOS header (`e_lfanew = 0x40`), COFF header (AMD64, `EXECUTABLE_IMAGE`, `LARGE_ADDRESS_AWARE`) and PE32+ optional header with zero timestamp and checksum; preferred base `0x140000000`, no `.reloc`, `DYNAMIC_BASE`, `HIGH_ENTROPY_VA`, `NX_COMPAT`, and `TERMINAL_SERVER_AWARE` on Windows |
| Sections | `.text` RX, `.rdata` R (read-only data then imports), `.data` RW, `.pdata`/`.xdata` R, `.rsrc` R; 4 KiB pages, 512-byte file alignment, empty sections omitted |
| Imports and unwind | per library in first-use order: 8-aligned IAT after read-only data in `.rdata` (directory 12), lookup table, descriptors (directory 1), hint/name entries and library names; `.pdata` (directory 3) and version-1 `.xdata` without handlers or chaining; subsystem 10 forbids imports (`EXE49`) and identity (`EXE51`) |
| Resources (`.rsrc`) | present when `Identity` is given (directory 2, ascending IDs, 8-aligned, US English 1033): `RT_VERSION` 1 (`VS_VERSION_INFO`, `040904B0` strings) and `RT_MANIFEST` 1 (`PerMonitorV2`, `longPathAware`, `asInvoker`, Windows 10/11, `windowsSettings` in `asm.v3` with per-element settings namespace) |

The UTF-8 manifest names `{company}.{product}.{file stem}` (replace non-ASCII-alphanumerics in each part with
`-`), type `win32`, architecture `amd64`, version as supplied and `uiAccess=false`. Windows ignores settings
under the wrong XML namespace. The fixed version uses the same four numbers for file and product, no flags or
date, `VOS_NT_WINDOWS32` and `VFT_APP`. Supply matching translation and strings for company, description, file
version, internal name (stem), original filename, product and product version.

`puckc link --platform windows --product {name} --company {name} --version {a.b.c.d}` takes the output filename,
defaults the description to the product and uses the numeric version for both strings unless `--description` or
`--version-text` overrides them. `PeIdentity.cs` restamps only the writer's own form, allowing for Authenticode.

## Refusals and laws

| Check | ELF | PE |
|---|---|---|
| Platform, subsystem and entry | Linux (`EXE01`), entry inside text (`EXE02`) | Windows image (`EXE40`), known subsystem (`EXE41`), nonempty text (`EXE42`), entry inside (`EXE43`) |
| Imports | Printable nonempty names (`EXE03`), unique symbol (`EXE04`), printable nonempty version if given (`EXE05`) | Unique DLL and symbol pairs of 1–255 nonspace printable ASCII characters per name. Ignore case only for DLLs (`EXE46`). |
| Fixups | Four bytes in code followed by 0–4 immediate bytes (`EXE06`), disjoint (`EXE07`), target within section or at import slot (`EXE08`) | Disjoint four-byte fields ending at or before the next instruction within text (`EXE44`), same target rules (`EXE45`) |
| Ranges | Loaded and RELRO ends below `2^31 − 1 − 4096` (`EXE09`). Symbol names unique and printable (`EXE10`), ranges nonempty inside text (`EXE11`) and disjoint (`EXE12`). | Sorted disjoint nonempty unwind ranges within text (`EXE47`). Each unwind record has four header bytes and the declared two-byte codes padded to an even count (`EXE48`). |
| Metadata | Only `rbp` frames list epilogues, strictly increasing in `[4, size)`, with room for the four-byte prologue (`EXE13`). | Identity strings of 1–128 characters without controls, surrogates or outer whitespace. Four version numbers in 0–65535 (`EXE50`). |

The `elf/` and `pe/` laws check the writers on both hosts and exercise loading and unwinding on the matching OS.
