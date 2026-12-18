# Executables

The stub is the only program the OS starts (choice 13, `release.md` §5), so it is the only product written in an OS
executable format: PE32+ for Windows (P3's writer) and ELF64 for Linux (`bootstrap/Executables/ElfWriter.cs`). Both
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

## 3. PE32+ (Windows)

P3's writer; its refusals start at `EXE40`.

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
| `EXE40`… | the PE writer's |

## Laws

`elf/image-digests` checks the SHA-256 of both hand-built images on every host. `elf/empty-data` writes an
exit-only image without a writable data section. `elf/refuse-*` exercises each refusal case on every host.

Linux also runs
`elf/hello-runs` (a hand-built image writes through libc, dlopens `libvulkan.so.1` and reads the instance version),
`elf/readelf` and `elf/sections` (every property above, through `readelf`), `elf/relro-holds` and
`elf/stack-not-executable` (the loader and kernel enforce RELRO and NX), `elf/traced-runs`, `elf/gdb-backtrace` (gdb
stops in a callback by name and walks compare → libc's qsort → inner → outer → `_start`), `elf/perf-report` (perf
attributes samples to our functions and unwinds the same chain from `.eh_frame`).
