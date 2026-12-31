# The first UEFI application under a firmware

2026-12-30, `uefi-port` at 208f6b6c10. The machine is QEMU 10.2.1 with EDK2 2025.11-3ubuntu7.4 (OVMF and AAVMF), in the local podman
image `localhost/uefi-emulator`, without a network, Secure Boot off. x86-64 ran by KVM on the Zen 4 cores of the Steam Machine, or fully
emulated (TCG) where that is said. **ARM64 is only emulated: a Cortex-A72 of QEMU is not a real one.**

## What was shown

| Run | The firmware starts it | Output |
|---|---|---|
| x86-64, KVM, `-cpu host` | yes | 16 sums, `# = 0000000000000000`, `puck: sums agree` |
| ARM64, TCG, `cortex-a72` | yes | the same 18 lines, letter for letter |
| x86-64, TCG, `max` and `Haswell` | yes | the same |
| x86-64, KVM, `Nehalem` (no AVX) | refused | the application prints nothing; the firmware: `failed to start Boot0002 .. Unsupported` |
| **x86-64, TCG, `SandyBridge` (AVX, no AVX2, no BMI2)** | yes | **crash: `#UD - Invalid Opcode`, no line of `puck:`** |
| x86-64, KVM, one constant changed by 1 | yes | `d !`, `# ! 0000000000000001`, `puck: sums differ` |

- **The entry turns AVX on, in ring 0.** In the menu of the firmware, with no application, `CR4` is `00000668` with `CPL=0`, by KVM and by TCG:
  bit 18, `OSXSAVE`, is off. In the dump of the crash above, inside of our application, it is `00040668`.
- The sums are those of the interpreter: `puckc check tests/processorsums src/std` ends with "No check failed" on this machine and holds the same constants.
- As a Linux program it links, but its entry takes the table of the firmware, so I did not run it. The comparison with Linux is by `check` only.

## Faults

1. **A processor with AVX but without the rest of ISA 1 is let in and crashes.** The start asks `CPUID` for XSAVE and AVX only (`spec/uefi.md`,
   the registers of AVX). The first instruction refused is `shrx rsi,r9,rcx` of BMI2, at 0x135b of the image. Smallest case: the image as it
   is and `-accel tcg -cpu SandyBridge`. KVM does not show it: there a feature that is left out is only hidden, and
   the real processor still runs it (`-cpu host,-bmi2` and `SandyBridge` by KVM both agree).
2. **A refused start says nothing itself.** What a person sees is `Unsupported` from this firmware, which then goes on to the network. It does not
   name the processor or AVX. Writing one line by the console of the firmware needs no AVX, so the start could say what is missing.
3. **The count of wrong sums is no error to the firmware.** With one wrong sum the application returns 1, and OVMF does not say `failed to start`,
   as it does for `Unsupported`. An error of UEFI has the top bit set. Whoever starts it without reading the console takes it for right.

## The commands

```
bootstrap/seed/puckc seed --make out/b --cores 4
out/b/puckc link tests/processorsums src/std --platform uefi --arch x86-64 --out-file out/u/BOOTx64.EFI
out/b/puckc link tests/processorsums src/std --platform uefi --arch arm64 --out-file out/u/BOOTAA64.EFI
git show origin/vnext-uefi:tools/uefi-emulator/boot.sh > boot.sh        each image in <folder>/EFI/BOOT/
sh boot.sh x86-64 x64 14
sh boot.sh arm64 a64 60
sh boot.sh --cpu Nehalem x86-64 noavx 14
sed 's/-enable-kvm/-accel tcg/' boot.sh > boot-tcg.sh
sh boot-tcg.sh --cpu max x86-64 t 45                                    and SandyBridge, Haswell
```

`CR4` of the firmware is from `info registers` in the monitor of the same QEMU. The output of each run, without the menu of the firmware, is in [uefi](uefi).
`puckc` cannot start an image for UEFI, so the shell script of the old branch did. SHA-256 of the images: x86-64 `c83995ed..`, ARM64 `a9d7e47a..`.

Not shown: a real ARM64 processor, a real machine's firmware, Secure Boot.
