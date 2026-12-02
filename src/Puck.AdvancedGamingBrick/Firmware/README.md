# Puck native AGB boot ROM firmware

This folder owns the source for the bundled 16 KiB ByteTerrace/Puck BIOS.
It is part of [`Puck.AdvancedGamingBrick`](../README.md), while the generated
image remains a firmware-owned runtime asset.
Its ARM exception handlers and Thumb service code execute on the same emulated
ARM7TDMI as a cartridge. There is no host-side SWI replacement and no dependency
on a retail BIOS image. The firmware source, original pixel lettering and chime,
and generated image are separately available under the Apache-2.0 or MIT
licenses in [LICENSE](LICENSE).

Address zero is the cold reset vector. Address `0x20` is the Puck fast-boot
entry: it follows the same native initialization and register handoff, omitting
only the visible wordmark, the sound and the MultiBoot receiver. Both entries retain the runtime SWI and
IRQ handlers. The firmware does not compare a cartridge's logo with a publisher
bitmap; branding is presentation, not cartridge admission or copy protection.

## Rebuilding

The repository command is `puck firmware agb`. Runtime loads use the same counted
`DerivedBytes` cache through `AgbFirmwareCompiler`, keyed by sources, deriving code
and LLVM identity. A miss compiles the sources; missing `clang` or `ld.lld` is
refused by name with the [machine setup](../../../docs/development/contributing.md#setting-up-a-machine) link.
Player publishing and `world prepare` prewarm the cache for toolchain-free players.
The repository contains only the sources and notices.
From the repository root with LLVM installed:

```powershell
dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll firmware agb --source src/Puck.AdvancedGamingBrick/Firmware --output artifacts/firmware/puck-agb.bin --clang "C:/Program Files/LLVM/bin/clang.exe" --linker "C:/Program Files/LLVM/bin/ld.lld.exe"
```

The command exports a fresh image; it never compares an image with committed bytes.
Builds make no
network requests and need no Nintendo SDK, libc, or compiler support library.
The linker rejects mutable ROM globals and payloads larger than 16 KiB, then
pads the image to exactly 16,384 bytes.

The source order is `entrypoint.s`, `boot.c`, `services.c`, `codec.c`, `math.c`,
`sound.c`, and `multiboot.c`. The assembly targets `armv4t-none-eabi`,
`arm7tdmi`, ARM state. The C files use the same target in Thumb state, C11,
`-Oz -ffreestanding -fno-builtin -fno-unwind-tables
-fno-asynchronous-unwind-tables -fomit-frame-pointer -Wall -Wextra -Werror`.
`firmware.ld` places the vector section first at address zero; LLD emits the
flat binary directly with `--oformat=binary`. `puck.h` is the shared native
interface, not a package API.

## Provenance and compatibility scope

Every file here is ByteTerrace's own work. The ARM-state entry point
(`entrypoint.s`: the exception vectors, cold and fast boot, SoftReset, the
MultiBoot hand-off, and the SWI and IRQ dispatchers) is written from GBATEK's
description of the BIOS (its RAM usage table, SoftReset, and the SWI and IRQ
conventions) and the ARM7TDMI exception model. The C services are written from
the public contracts in
[GBATEK](https://mgba-emu.github.io/gbatek/#biosfunctions), the independently
documented [M4A song format](https://github.com/ipatix/m4a2s/blob/master/sappy%20(by%20Bregalad).txt),
and player-management facts from the [GBA BIOS Reference](https://retrointernals.github.io/gba-bios-reference/).
Ambiguous legacy layouts are checked by running caller-authored fixtures against
an explicitly supplied retail image and inspecting returned registers and RAM;
the harness reports only returned values and caller-owned memory. It neither
exports the retail image nor disassembles its instructions.
The ArcTan polynomial is derived from a degree-11 odd Chebyshev series scaled to
the documented fixed-point range, with reciprocal reduction when `|u| > 1`.
Sine and equal-tempered pitch tables are generated from their formulas, not
extracted from ROM bytes.

No third-party BIOS code, boot artwork, retail-BIOS decompilation or Nintendo
firmware image is included.

This replacement does not claim retail instruction timing or undocumented
register/flag parity. The SoundArea PCM driver and native music sequencer are
independent implementations. Legacy SWIs `0x20..0x24`, common exported track
commands, and first-tick initialization have black-box RAM-contract coverage;
all 36 exported slots have native handlers, including termination for reserved
commands. Fixed-rate stereo PCM has 96-sample stereo and channel-state fixtures.
Additional independent fixtures cover six resampling ratios, all twelve sample
rates, reverb inputs, mixer overflow, gate/release behavior, fade dynamics,
modulation, drum pitch/pan overrides, pseudo-echo, and installed PSG extension
callbacks for all four oscillator types. PSG synthesis belongs to those
cartridge-installed extension callbacks; it is not a bundled copy of a
cartridge sound library. Guard fixtures verify native Main/Mode/Clear locking,
nested-call refusal, VSync decisions and queued-PCM preservation. Sequencer
fixtures exercise branching, nested patterns, repeats, finite and tied notes,
and sample-loop boundaries. These are bounded contracts, not a
claim of exhaustive sequencer, PCM or instruction-timing parity. The native
MultiBoot sender and cold-boot
receiver follow the documented link protocol. The receiver is selected when
START and SELECT are held together or no cartridge is detected. A native
peer fixture verifies every modeled wire exchange, encrypted payload and native
downloaded-program handoff in both normal speeds and multiplayer with one or
three children. Multiplayer fixtures also check checksum rejection, empty
cartridge entry, suspended-link replay and repeated reconnection. This proves
those protocol paths, not electrical link timing or every commercial client.
The checksum SWI returns the documented compatibility value; identify this
firmware by its bytes, never by that SWI result.

Source reproducibility establishes which firmware was built. It does not
establish hardware accuracy. Durable service, IRQ, cold/fast boot, frame, and
PCM checks belong in the [Advanced Post battery](../../Puck.AdvancedGamingBrick.Post/README.md),
with independent expected values and explicit asset-gated skips.

## Documentation

📚 [Machine emulation manual](../../../docs/emulation/README.md) · 🛠️ [Contributing to Puck](../../../docs/development/contributing.md)
