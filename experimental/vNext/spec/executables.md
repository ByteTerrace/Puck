# Executables

The selector and the stub are the only programs the OS starts (the selector launches the stub, which maps every other
product as PKM; choice 13, `release.md` §4 and §5), so they are the only products written in an OS executable format: PE32+ for Windows (P3's writer) and ELF64 for Linux (`bootstrap/Executables/ElfWriter.cs`). Both
writers take one record, `ExecutableImage` (`bootstrap/Executables/ExecutableImage.cs`), which the compiler (P1)
produces; the record is the definition, and this file says what the writers make of it and what they refuse.

## 1. The image

- **Code, read-only data, data**: three byte sections. Code is read and executed, read-only data read, data read and
  written; no section is ever writable and executable at once.
- **Imports**: `(library, symbol, version)`. Each import is one 8-byte slot (the IAT on PE, the GOT on ELF) that the
  loader binds before the entry runs. `version` names an ELF symbol version node (`GLIBC_2.34`); PE ignores it.
- **Fixups**: the code holds no absolute address. Each fixup is a RIP-relative displacement at `At` that becomes
  `address(target) + TargetOffset - address(code + NextInstruction)`; an import fixup's `TargetOffset` is 8 × the
  import's index.
- **Entry**: an offset in code.
- **Unwind** (PE): Windows x64 function-table rows with their `UNWIND_INFO`.
- **Symbols** (optional): `(name, offset, size, frame, epilogues)` per function, for debuggers and profilers. `frame`
  is the Puck ABI's (`abi.md` §1): `rbp`, a function that begins `push rbp; mov rbp, rsp` and keeps `rbp` as its
  frame pointer, with `epilogues` the offsets of each `ret` reached after `rbp` is restored; `leaf`, a function that
  never moves `rsp`; `entry`, the process entry, where unwinding stops.
- **Identity** (optional, PE): the release's product, company and version, what this program is, and its file's name. The
  stub and the selector of a release carry it; ELF ignores it.

## 2. ELF64 (x86-64 Linux)

An `ET_DYN` position-independent executable, file offsets equal to virtual addresses, written with no linker:

| Property | How |
|---|---|
| Interpreter | `PT_INTERP` `/lib64/ld-linux-x86-64.so.2` |
| Libraries | one `DT_NEEDED` per library, in import order |
| Imports | `.dynsym` undefined global functions, one `.got` slot each, `R_X86_64_GLOB_DAT` in `.rela.dyn` |
| Versions | `.gnu.version` (`DT_VERSYM`) and `.gnu.version_r` (`DT_VERNEED`), one need per (library, version) |
| Binding | `DT_BIND_NOW`, `DT_FLAGS` `BIND_NOW`, `DT_FLAGS_1` `NOW PIE`: every slot is bound before the entry |
| Segments | `PT_LOAD` R (headers, linking and unwind tables, `.rodata`), RX (`.text`), RW (`.dynamic`, `.got`, then `.data` on its own page) |
| RELRO | `PT_GNU_RELRO` over `.dynamic` and `.got`, ending on the page boundary before `.data` (glibc rounds its end down) |
| Stack | `PT_GNU_STACK` RW, never executable |
| Debugger | `DT_DEBUG`, where ld.so stores `r_debug` so gdb finds the loaded libraries |
| Symbols | `.symtab` and `.strtab`: each symbol a local function in `.text`; section headers and `.shstrtab` |
| Call frames | `.eh_frame`: one CIE (CFA = `rsp + 8`, return address at CFA − 8) and one FDE per symbol (an `rbp` frame's prologue and epilogues; an `entry`'s undefined return address); `.eh_frame_hdr` with its sorted table, located by `PT_GNU_EH_FRAME` |

The formats are the System V gABI and ELF-64 1.5, the AMD64 psABI 1.0 (DWARF registers rsp 7, rbp 6, rip 16; §4.4
relocations), DWARF 5 §6.4 and the LSB Core 5.0's `.eh_frame`, `.eh_frame_hdr` (§10.6) and symbol versioning (§10.7).

## 3. PE32+ (Windows and UEFI)

`bootstrap/Executables/PeWriter.cs`, written with no linker; its refusals start at `EXE40`. The subsystem is the
image's: 2 (Windows GUI) for `stub win`, 3 (console) for tools, 10 (EFI application) for a `stub efi` later.

| Property | How |
|---|---|
| Headers | a DOS header (`MZ`, `e_lfanew` 0x40), the COFF header (AMD64; `EXECUTABLE_IMAGE`, `LARGE_ADDRESS_AWARE`, relocations not stripped) and the PE32+ optional header; no timestamp and no checksum, so the same image gives the same bytes |
| Sections | `.text` RX; `.rdata` R (read-only data, then the import table); `.data` RW; `.pdata` and `.xdata` R; `.rsrc` R; each on its own 4 KiB page, 512-aligned in the file; a section with no bytes is left out; none is writable and executable |
| Imports | per library, in first-use order: the IAT first in `.rdata` (data directory 12, so the loader fills it and leaves it read-only), the lookup table, the descriptors (directory 1), the hint/name entries and the library names; an import fixup lands on its IAT slot |
| Unwind | `.pdata` (directory 3) holds one `RUNTIME_FUNCTION` per `Unwind` row, its `UNWIND_INFO` in `.xdata` (version 1, no handlers, no chained entries) |
| Resources | with an `Identity`, `.rsrc` (directory 2): type, name and language directories, ids ascending, no named entries, then the data entries and the resources, 8-aligned. They are `RT_VERSION` 1 and `RT_MANIFEST` 1, both in US English (1033). Without one there is no section |
| Manifest | UTF-8: `assemblyIdentity` (`win32`, `amd64`, the version, `{company}.{product}.{file stem}` with every character but ASCII letters and digits a `-`); `supportedOS` Windows 10 and 11; `asInvoker`, no `uiAccess`; `dpiAwareness` `PerMonitorV2`; `longPathAware` |
| Version | `VS_VERSION_INFO`: a `VS_FIXEDFILEINFO` with the version as the file's and the product's, no flags, `VOS_NT_WINDOWS32`, `VFT_APP`, no date; one `StringTable` `040904B0` with the strings `VERSIONINFO` requires (`CompanyName`, `FileDescription`, `FileVersion`, `InternalName`, `OriginalFilename`, `ProductName`, `ProductVersion`); the matching `Translation` |
| Base | preferred 0x140000000 but no base relocations, since the code is RIP-relative: `DYNAMIC_BASE` and `HIGH_ENTROPY_VA` let the loader place it anywhere (measured above 4 GiB), `NX_COMPAT`, and `TERMINAL_SERVER_AWARE` for Windows subsystems |
| UEFI | subsystem 10, no import table (`EXE49`): an EFI application reaches the firmware through the system table its entry receives. Whether UEFI firmware loads a PE with no `.reloc` at a base other than its preferred one is unverified until the EFI door opens (the headers are checked, the image is not run) |
| Symbols | ignored: the PE's unwind data is `Unwind` |

The format is Microsoft's PE/COFF specification and its x64 exception handling (`RUNTIME_FUNCTION`, `UNWIND_INFO`).
Its resources are the same specification's [.rsrc section](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format#the-rsrc-section),
the manifest is of the [application manifest](https://learn.microsoft.com/en-us/windows/win32/sbscs/application-manifests) schema and the
version is a [VS_VERSIONINFO](https://learn.microsoft.com/en-us/windows/win32/menurc/vs-versioninfo) with the strings the
[VERSIONINFO statement](https://learn.microsoft.com/en-us/windows/win32/menurc/versioninfo-resource) requires. In the manifest
`windowsSettings` is in `asm.v3` and each setting names the settings namespace itself; Windows ignores the settings, silently,
where `windowsSettings` names it for them.

`puckc link --platform windows --product {name} --company {name} --version {a.b.c.d} [--version-text {text}]
[--description {text}]` gives the identity; the file's name is the output's, the description is the product unless given, and
`FileVersion` and `ProductVersion` read the version's text, its numbers unless given. `bootstrap/Executables/PeIdentity.cs` reads an
identity back and replaces it, only in a file that is exactly what this writer makes, its Authenticode signature aside (`pe/stamp`); `puck-channel release` stamps a
release's version with it (`release.md` §5). The writer stamps nothing of its own: no
toolchain's mark, date or name.

## Refusals

| Code | Text |
|---|---|
| `EXE01` | `the image is for {platform}, and the ELF writer writes Linux executables; give it to the PE writer` |
| `EXE02` | `the entry offset {offset} is not inside the {n} bytes of code; point it at the entry's first instruction` |
| `EXE03` | `import '{library}' '{symbol}' has an empty name or a character outside printable ASCII; name the library by its soname and the symbol as the library exports it` |
| `EXE04` | `symbol {name} is imported {n} times; the loader binds a name once, so import it once and share its slot` |
| `EXE05` | `import {symbol} names version '{version}', which is empty or not printable ASCII; give the version node as the library defines it (GLIBC_2.34) or none` |
| `EXE06` | `the fixup at {at} (next instruction {next}) does not name a displacement inside the {n} bytes of code followed by at most four immediate bytes; fix the compiler's fixup` |
| `EXE07` | `the fixups at {a} and {b} overlap; each patches its own four bytes` |
| `EXE08` | `the fixup at {at} targets offset {offset} of the {n} bytes of {section}; point it inside its section` (an import fixup also names an 8-byte slot) |
| `EXE09` | `the executable would span {n} bytes, past rel32's 2 GiB reach; split the stub's code and data` |
| `EXE10` | `symbol '{name}' is empty, not printable ASCII, or named twice; give each function one unique name` |
| `EXE11` | `symbol {name} covers [{start}, {end}), which is empty or leaves the {n} bytes of code; give its offset and size in the code` |
| `EXE12` | `symbols {a} and {b} overlap; each byte of code belongs to one function` |
| `EXE13` | `symbol {name} has an rbp frame but is shorter than push rbp; mov rbp, rsp or lists epilogues outside (4, size) or out of order`, or `has a leaf or entry frame, which has no epilogues to list` |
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
| `EXE50` | `the program's {field} '{text}' is not 1 to 128 characters with no control character and no space at an end; …`, or `the program's version '{text}' is not four numbers of 0 to 65535 with points between, as in 1.2.3.0; give the release's version` |
| `EXE51` | `an EFI application names a product, but UEFI reads neither a manifest nor a version; leave its identity out` |

## Laws

`elf/image-digests` checks the SHA-256 of both hand-built images on every host. `elf/empty-data` writes an
exit-only image without a writable data section. `elf/refuse-*` exercises each refusal case but `EXE09` on every host.

Linux also runs
`elf/hello-runs` (a hand-built image writes through libc, dlopens `libvulkan.so.1` and reads the instance version),
`elf/readelf` and `elf/sections` (every property above, through `readelf`), `elf/relro-holds` and
`elf/stack-not-executable` (the loader and kernel enforce RELRO and NX), `elf/traced-runs`, `elf/gdb-backtrace` (gdb
stops in a callback by name and walks compare → libc's qsort → inner → outer → `_start`), `elf/perf-report` (perf
attributes samples to our functions and unwinds the same chain from `.eh_frame`).

Windows runs `pe/run-hello` (a hand-built image writes through kernel32's `WriteFile`, finds its own function-table
entry with ntdll's `RtlLookupFunctionEntry`, loads `vulkan-1.dll` with `LoadLibraryW`, reads the instance version
through `GetProcAddress` and exits 0, printing the version and the base it was loaded at) and `pe/defender` (no
detection, no Defender event naming the emitted files but its sending one to Microsoft (2050), and a clean scan of them;
`stub/defender` asks the same of every stub and selector the laws make). `pe/headers` and `pe/headers-efi` read every property of
§3 back with a reader written from PE/COFF apart from the writer, and `pe/refusals` exercises `EXE40`–`EXE51`, on
every host. `pe/resources` walks `.rsrc` with .NET's `PEReader` on every host, and on Windows `pe/resources-windows` reads the
version through the version API and the manifest through an activation context. The EFI check also reads the [PE/COFF](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format)
headers and entry bytes through .NET's `PEReader`. On Windows, `pe/virtual-unwind` captures a live x64 context inside
a second emitted image. Two calls to [RtlVirtualUnwind](https://learn.microsoft.com/en-us/windows/win32/api/winnt/nf-winnt-rtlvirtualunwind)
check RIP and RSP from the inner function to its caller and back to Windows.
