# UEFI

A machine without an operating system is started by its firmware, as UEFI 2.11 describes it. `puckc` makes programs
for it on x86-64 and on [ARM64](arm64.md). Each rule names the section that it rests on.

| Short | Document |
|---|---|
| UEFI | UEFI Specification 2.11 |
| PE | Microsoft, PE Format (the page has no section numbers, so its headings are named) |

## 1. What there is

`puckc link <path>.. --platform uefi [--arch x86-64|arm64]` makes an application of the modules of the paths and
those that they import (§2, §3). It reaches the firmware through the system table that its `entry` gets, and
[`tests/processorsums`](../tests/processorsums/processorsums.puck) and
[`tests/uefisystemtrials`](../tests/uefisystemtrials/uefisystemtrials.puck) are such programs. The UEFI target has
[`src/system/uefi`](../src/system/README.md) (`Startup`, `Streams`, `Disk` over `MemoryFiles`, `Threads`, `Processes`),
the launcher host ([`src/host/uefi/os.puck`](../src/host/uefi/os.puck) and
[`src/host/uefi/firmware.puck`](../src/host/uefi/firmware.puck)), and the node (`os uefi` in
[`src/os/uefi/node.puck`](../src/os/uefi/node.puck) with `Uefi`, `UefiUsb`, `UefiDatagramSockets`, and
`SoftwareCard`). Both the launcher and standalone applications have x86-64 and ARM64 targets.

A program for UEFI is refused where it imports a function of a library (`EXE03`), and where a chain of its calls takes
more than the stack of a thread (`R008`, 16 MiB minus 64 KiB, with 8 MiB charged to a call into the firmware, as on
Windows and Linux). The firmware calls with at least 128 KiB and promises no more (UEFI §2.3.4, §2.3.6), so the start
takes 4,097 pages via `BootServices->AllocatePages` for a 16 MiB stack above a 4 KiB guard page (marked `EFI_MEMORY_RP`
where `EFI_MEMORY_ATTRIBUTE_PROTOCOL` is present, UEFI §37.7.1), switches to it before calling `entry`, and frees it on
return. Where the firmware cannot set the guard, the stack still has its full size. If clearing the guard fails, the
start keeps the allocation so the firmware cannot reuse an unreadable page. Failure to clear or free returns an error.
It has no [handler of stops](executables.md#4-a-program-that-stops-itself). `--isa upper` is refused: who
starts a program here has not asked what the processor has.

## 2. The image

[`Pefile`](../src/compiler/link/pefile.puck) writes the application as it writes a program for Windows, with these
differences. A test there holds the fields.

| Property | Encoding | Rests on |
|---|---|---|
| Machine | `0x8664` for x86-64, `0xAA64` for ARM64 | UEFI §2.1.1; PE "Machine Types" |
| Subsystem | 10, `EFI_APPLICATION` | UEFI §2.1.1; PE "Windows Subsystem" |
| Imports | none. The services come through the system table that the entry gets. | UEFI §4.1.1 |
| Sections | `.text` RX, `.rdata` R, `.data` RW, `.reloc` R, each left out where it has no byte. Pages of 4 KiB, file offsets of 512 bytes. No `.pdata`, `.xdata` or `.rsrc`: no system unwinds here or asks who the program is. | PE "Optional Header Windows-Specific Fields" |
| Relocations | Directory 5 names `.reloc`, which holds one block of 12 bytes for the page at 0 with two entries of the type `ABSOLUTE`. `RELOCS_STRIPPED` is clear. | PE "Base Relocation Types" |
| Traits | `EXECUTABLE_IMAGE`, `LARGE_ADDRESS_AWARE`; `DYNAMIC_BASE` and `NX_COMPAT`. Times and checksum are zero. | PE "DLL Characteristics" |
| File | `\EFI\BOOT\BOOTx64.EFI` or `\EFI\BOOT\BOOTAA64.EFI` on a medium | UEFI §3.5.1.1, Table 3.2 |

The firmware loads all sections, applies the fix-ups and calls the entry (UEFI §2.1.1, §2.1.2). Code of this compiler
reaches everything by distances ([executables](executables.md#1-the-image)), so there is nothing to fix up. The block of
two entries that mean nothing is there because the firmware is told by the directory that an image can be moved: an
`ABSOLUTE` entry "is skipped" (PE).

An image whose signature or hash is not in the firmware's `db` is not started on a machine with Secure Boot on (UEFI
§32.5.1). `puckc` signs nothing.

## 3. The entry

The firmware calls with the handle of the image and the address of the system table. The program's `entry(start)` gets
the address of these two words. On ARM64 a third word points to a function of two addresses, the start and end
of a range of whole pages, with the end excluded. Before executing the code that it wrote there, the launcher
calls this function to clean data cache lines to the point of unification and invalidate instruction cache lines
over the same range. The two sizes come from `CTR_EL0`. The function itself runs from the firmware-loaded image.

A `0` that the entry returns goes back to the firmware as `EFI_SUCCESS`. Any nonzero `u32`
code goes back with bit 63 set (`0x8000000000000000 | code`), so the firmware treats it as an `EFI_ERROR` (UEFI
§4.1.1, Appendix D).

`foreign c` is the convention of the firmware in such a program ([thunks](abi.md#2-foreign-thunks)).

| | x86-64 | ARM64 |
|---|---|---|
| Convention | that of Microsoft: `rcx rdx r8 r9`, then the stack above 32 bytes of shadow space (UEFI §2.3.4.2) | AAPCS64 (UEFI §2.3.6.4) |
| The firmware keeps | `rbx rbp rdi rsi r12`–`r15`, `xmm6`–`xmm15` | `x19`–`x29`, `sp`, the low 64 bits of `v8`–`v15` |
| State that both sides want | `MXCSR` `0x1F80`, direction flag clear | `FPCR` 0. `x18` is never touched (UEFI §2.3.6.4). |
| Where the code runs | ring 0 in long mode, all memory mapped at its own address (UEFI §2.3.4) | EL2 or EL1 as the firmware chose, MMU on, memory at its own address (UEFI §2.3.6) |

**The registers of AVX.** The firmware promises the registers of SSE and no more: UEFI §2.3.4 names `MXCSR` and the
direction flag, and says nothing of `CR4.OSXSAVE` or `XCR0`. All code of Puck for x86-64 counts on AVX
([ABI §1](abi.md#1-the-puck-abi)). So the function that the firmware enters, which has no AVX itself
([`Thunks.make_start_returning`](../src/compiler/thunks.puck)), does what a system does before any other code runs:

1. `CPUID` has to report all of ISA 1 ([ABI §1](abi.md#1-the-puck-abi)): basic leaves up to 13, leaf 1 `ecx` (SSE3,
   PCLMULQDQ, SSSE3, FMA, CMPXCHG16B, SSE4.1, SSE4.2, MOVBE, POPCNT, AES, XSAVE, AVX, F16C), leaf 7 subleaf 0 `ebx`
   (BMI1, AVX2, BMI2, ADX), extended leaf `0x80000001` `ecx` (LAHF/SAHF, LZCNT), and leaf 13 subleaf 0 `eax` (x87,
   SSE, AVX states). Without all of them it writes `puck: CPU lacks <feature>\r\n` by the firmware's console
   (`ConOut->OutputString`, UEFI §12.4), without using AVX, and returns `EFI_UNSUPPORTED` before any other code runs.
2. It sets `CR4.OSXSAVE`, bit 18 (Intel SDM Vol. 3 §2.5), without which `XSETBV` is undefined.
3. It sets in `XCR0` the states x87, SSE and AVX, bits 0 to 2, and the three of AVX-512, bits 5 to 7, each where
   `CPUID` leaf 13 reports it (Intel SDM Vol. 1 §13.3).
4. Before it returns to the firmware it clears the upper halves and puts `XCR0` and `CR4` back.

While they are on, the firmware's timer interrupts the program. A handler of the firmware that saves with `fxsave`
keeps no upper half of a `ymm` register, so the halves live only as long as that firmware is built without VEX code.
No document promises that.

**ARM64 checks no processor.** The refusal above is that of x86-64 alone. The function that the firmware enters on ARM64
reads no identification register, so on a processor that lacks an instruction of the code the program stops at that
instruction with an undefined instruction exception, and says nothing of its own.

### 3.1 Memory

The launcher stays in boot services. It takes whole pages and zeros them before use. A reservation includes
its backing pages. The count before the returned address lets the launcher free the whole allocation by address
alone (UEFI §7.2). A separate page below a thread stack serves as a guard where the firmware supports it.

### 3.2 Mapped code

The node has platform 4. World plans keep platform 0. The processor selects the code for both from the release.
On x86-64 the platform slot of a call to the firmware selects Win64. On ARM64 the launcher uses the routine
passed by the entry to publish new instructions before running them. Where available, the memory attribute
protocol makes code read-only and executable and protects read-only data from execution (UEFI §37.7).

### 3.3 Time and threads

The host measures the counter over a firmware stall and uses elapsed time for scheduling and deadlines
(UEFI §7.5.2). Neither this counter nor the firmware calendar supplies simulation time. A thread yields
when it waits. Only the boot processor calls firmware. It can hand computation to other processors on x86-64.

The [launcher procedures](../src/host/uefi/armfirmware.puck) keep the twelve registers `x19` through `x30` on
the outgoing stack. A new stack starts with a record of the same size. All threads take turns on the boot
processor. The helpers of the x86-64 host use its interrupt table and run only there.

### 3.4 Faults

On x86-64 the host copies the interrupt table and replaces entries 0, 1, 6, 12, 13 and 14. If any entry lies
outside the table the launch fails. On ARM64 the host saves the interrupt mask and vector base of the current exception level and
installs its own vectors with interrupts masked. An exception switches to a separate stack before storing
anything. The handler records the fault and resumes at the saved return of the protected call. A turn outside
a protected call restores the firmware's vector base before restoring its interrupt mask.

### 3.5 The picture

The node takes the current graphics output mode (UEFI §12.9). The software card draws bands directly into
the screen after the node checks its address, pitch and size. With `PixelBltOnly` the card instead needs
four bytes per screen pixel from its graphics pool. The frame thread sends the complete picture with
`EfiBltBufferToVideo`. A failed transfer loses the display.

### 3.6 Input

The USB callback puts reports into a ring. The node reads keyboard and mouse boot reports and gamepad
input when it pumps events (UEFI §17.2.8). The text console has strokes without releases. The node
supplies both edges of a stroke when the console is the source.

### 3.7 Sound

The node declines audio output.

### 3.8 Storage

The launcher looks for the volume of the loaded image. A network boot starts with files in memory.
Only `--volume` in the image's own load options can ask it to find a writable volume. Neither a file
nor an HTTP reply can give that permission. The host seeks to the end on every append and flushes logs
periodically because power can go before a file is closed (UEFI §13.5).

**A power cut can lose a save.** `Os.rename` removes the file at the target before it renames, since the firmware's file
protocol has no call that puts one file in the place of another. Between the two neither name holds the new entry under
the target, and the old one is gone. The store counts on a move in one step ([release](release.md)), so it is not to be
kept on a volume of real hardware until this is mended. In an emulator nothing of value rides on it. A game from
`puckc package --platform uefi` keeps its store on the stick that it starts from, so whoever makes one is told (§5).

### 3.9 Network

The launcher can fetch arguments and an update channel. A network boot can use the boot server's address,
or the launch can name a server with `--server a.b.c.d:port`. The host's TCP and UDP services do not provide
datagram sockets to a world. The node reports those unavailable.

### 3.10 Console

The host uses firmware text output until the window opens, then serial output where available.
It also writes `/console.txt` on a volume and can send lines by UDP to `--console-at a.b.c.d:port`.
The command needs a complete `puck: ended <code>` line to know how the launcher ended.

### 3.11 A machine without a disk

An unsigned trial needs a successful read of a single zero byte from `SecureBoot`. An unknown value
refuses the trial. The store needs `EFI_RNG_PROTOCOL` for draft names even in memory. A seed for a new
world is separate and never replaces the identity in an existing save.

## 4. Files in memory

[`MemoryFiles`](../src/host/uefi/memoryfiles.puck) keeps files and folders in memory of who begins it, for a machine
that writes to no disk. [`src/system/uefi/disk.puck`](../src/system/uefi/disk.puck) backs `Disk` with it, and
[`src/host/uefi/os.puck`](../src/host/uefi/os.puck) uses it when a launcher boots over the network without `--volume`.
[`tests/memoryfiletrials`](../tests/memoryfiletrials/memoryfiletrials.puck) tries it under a system.

## 5. Trying it

`puckc run <world> --platform uefi` compiles the worlds with CPU shader stages, the `Uefi` node, and the UEFI host,
lays out `<store>-uefi/EFI/BOOT/BOOTx64.EFI` (`BOOTAA64.EFI` with `--arch arm64`), `arguments.txt`, and `/puck`,
and boots it via `puckc emulate` (or
`--emulator <command>`). Passing `--at 127.0.0.1:<port>` serves the boot medium, `/boot.ipxe`, and the unsigned `test`
channel over HTTP while receiving UDP console lines on the same port. `puckc emulate <folder>` boots a FAT volume in
`localhost/uefi-emulator:latest` (OVMF for x86-64, AAVMF for ARM64), and `puckc emulate --netboot --out <dir> -- <run
args>` runs an HTTP netboot test inside the container. `puckc states --platform uefi` compares final world states
against `spec/states.txt` and checks moving a store halfway between UEFI and the host in both directions.

`puckc package <folder> --platform uefi --out <new folder>` makes the same boot folder for x86-64 and boots nothing:
`<new folder>/run/<store>-uefi`. Its `EFI` and `puck` go to the top of a FAT32 volume, such as a USB stick, from which
the firmware starts `\EFI\BOOT\BOOTx64.EFI` (UEFI §3.5.1.1). Secure Boot has to be off (§2). The workshop of the
[website](../src/site/README.md#what-a-world-that-is-taken-out-needs) makes the same folder as a ZIP in the browser, and
says there what such a game lacks.

`puckc emulate <folder>` only reads the folder. It writes the console, the last picture and what the volume held at the
end into `<folder>-emulated`, a folder that it makes. It ends with 0 only if the console shows a guest that ended well
(`puck: ended 0`, or the verdict of a trial) with nothing behind that line that says something failed, and the guest
itself switched the machine off before its time was up. A machine that was reset counts as switched off. A copy back of
a store is used only if the file `complete`, written behind it, tells the files and bytes that are there. With `--netboot` the checkout and `puckc` are read-only, `--out` alone is
written, and `--disk` takes a regular file, which the guest cannot change. A container has a name, a limit of time,
memory and cores, and is removed by its name when the command is done with it. A console or serial log ends at 16 MiB,
and a run whose log was cut fails. A disk without room for the run is refused. `states --platform uefi` boots nothing
more after the first boot that fails, or after three hours.
With `states --platform uefi stroll --emulator out/no-firmware` and no such file, the command must say
`stroll did not play to its end on UEFI` and exit 1, including when it writes its cache on exit.
Use `--arch arm64` on `states` to run those checks on ARM64. In the emulator, x86-64 with the host CPU uses KVM.
Other named processors use TCG so a missing instruction really is unavailable.
