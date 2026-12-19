# Executables

The selector and stub are the only OS executables; both linkless writers (`bootstrap/Executables/ElfWriter.cs` and
`PeWriter.cs`) emit from one compiler-produced `ExecutableImage` record (`ExecutableImage.cs`).

## 1. The image

- **Code, read-only data, data:** three byte sections mapped RX, R and RW; no section is ever writable and executable.
- **Imports:** `(library, symbol, version)` entries, each occupying one 8-byte slot (IAT on PE, GOT on ELF) bound by the
  OS loader before entry (`version` names an ELF symbol version such as `GLIBC_2.34` and is ignored on PE).
- **Fixups:** code holds no absolute addresses; each fixup patches a RIP-relative `disp32` at `At` to
  `address(target) + TargetOffset - address(code + NextInstruction)` (`TargetOffset = 8 × index` for imports).
- **Entry:** byte offset of the entry point in `code`.
- **Unwind (PE):** Windows x64 `RUNTIME_FUNCTION` rows and version-1 `UNWIND_INFO`.
- **Symbols (optional, ELF):** `(name, offset, size, frame, epilogues)` per function, with `frame` equal to `rbp`,
  `leaf` or `entry` (`spec/abi.md` §1).
- **Identity (optional, PE):** release product, company, version, description and file name; ignored on ELF.

## 2. ELF64 (x86-64 Linux)

An `ET_DYN` position-independent executable with file offsets equal to virtual addresses:

| Property | Encoding |
|---|---|
| Interpreter and libraries | `PT_INTERP` `/lib64/ld-linux-x86-64.so.2`; one `DT_NEEDED` per library in import order |
| Imports and versions | `.dynsym` undefined globals, one `.got` slot each with `R_X86_64_GLOB_DAT` in `.rela.dyn`, `.gnu.version` (`DT_VERSYM`) and `.gnu.version_r` (`DT_VERNEED`) |
| Binding and debugger | `DT_BIND_NOW`, `DT_FLAGS` `BIND_NOW`, `DT_FLAGS_1` `NOW PIE`; `DT_DEBUG` for `ld.so` |
| Segments and protections | `PT_LOAD` R (headers, link/unwind tables, `.rodata`), RX (`.text`), RW (`.dynamic`, `.got`, then `.data` on its own page); `PT_GNU_RELRO` ending on the page boundary before `.data`; `PT_GNU_STACK` RW |
| Symbols and call frames | `.symtab`, `.strtab`, `.shstrtab`; `.eh_frame` (one CIE `CFA = rsp + 8` and one FDE per symbol) and sorted `.eh_frame_hdr` via `PT_GNU_EH_FRAME` |

## 3. PE32+ (Windows and UEFI)

Subsystems: `2` Windows GUI (`stub win`), `3` console (tools), and `10` EFI application (Open: UEFI loading of a PE
without `.reloc` away from its preferred base is unverified).

| Property | Encoding |
|---|---|
| Headers and base | DOS header (`e_lfanew = 0x40`), COFF header (AMD64, `EXECUTABLE_IMAGE`, `LARGE_ADDRESS_AWARE`) and PE32+ optional header with zero timestamp and checksum; preferred base `0x140000000`, no `.reloc`, `DYNAMIC_BASE`, `HIGH_ENTROPY_VA`, `NX_COMPAT`, and `TERMINAL_SERVER_AWARE` on Windows |
| Sections | `.text` RX, `.rdata` R (read-only data then imports), `.data` RW, `.pdata`/`.xdata` R, `.rsrc` R; 4 KiB pages, 512-byte file alignment, empty sections omitted |
| Imports and unwind | per library in first-use order: IAT first in `.rdata` (directory 12), lookup table, descriptors (directory 1), hint/names; `.pdata` (directory 3) and version-1 `.xdata` without handlers or chaining; subsystem 10 forbids imports (`EXE49`) and identity (`EXE51`) |
| Resources (`.rsrc`) | present when `Identity` is given (directory 2, ascending IDs, 8-aligned, US English 1033): `RT_VERSION` 1 (`VS_VERSION_INFO`, `040904B0` strings) and `RT_MANIFEST` 1 (`PerMonitorV2`, `longPathAware`, `asInvoker`, Windows 10/11, `windowsSettings` in `asm.v3` with per-element settings namespace) |

`puckc link --platform windows --product {name} --company {name} --version {a.b.c.d} [--version-text {text}]
[--description {text}]` sets identity; `bootstrap/Executables/PeIdentity.cs` reads and restamps it (`spec/release.md` §5)
without adding toolchain marks or dates.

## Refusals and laws

`ElfWriter.cs` refuses `EXE01`, `EXE02`, `EXE03`, `EXE04`, `EXE05`, `EXE06`, `EXE07`, `EXE08`, `EXE09`, `EXE10`,
`EXE11`, `EXE12`, `EXE13`; `PeWriter.cs` refuses `EXE40`, `EXE41`, `EXE42`, `EXE43`, `EXE44`, `EXE45`, `EXE46`,
`EXE47`, `EXE48`, `EXE49`, `EXE50`, `EXE51`. The `elf/*` and `pe/*` laws (`ElfLaws.cs`, `PeLaws.cs`) verify deterministic
digests, headers, refusals, `.rsrc` stamping, execution, unwinding and clean Windows Defender scans.
