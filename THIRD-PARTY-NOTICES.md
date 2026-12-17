# Third-Party Notices — ByteTerrace.Puck

ByteTerrace.Puck is distributed under the [Apache License 2.0](LICENSE.md). The firmware bundled
with the emulated GamingBrick machines is ByteTerrace's own work, written from public hardware
documentation with no retail BIOS image or code, and is dual-licensed under the Apache License 2.0
or the MIT License; its notices are
[`Puck.HumbleGamingBrick/Firmware/LICENSE`](src/Puck.HumbleGamingBrick/Firmware/LICENSE) and
[`Puck.AdvancedGamingBrick/Firmware/LICENSE`](src/Puck.AdvancedGamingBrick/Firmware/LICENSE).

The components below are **not** original to Puck. Each keeps its **own** license and copyright;
those licenses permit redistribution inside this work. **None of them is copyleft** — no
dependency places conditions on the engine's own license. Where a component is redistributed in
a build, its own license travels with it as that license requires.

This file is the root inventory. The bare-metal target keeps its own, more detailed notice at
[`experimental/Puck.BareMetal/NOTICE.md`](experimental/Puck.BareMetal/NOTICE.md); it is the
authoritative source for that subtree and is summarized (not duplicated) here. Research,
algorithms, and techniques the engine implements — which carry no redistribution obligation —
are credited in [`ACKNOWLEDGMENTS.md`](ACKNOWLEDGMENTS.md).

---

## Redistributed in the core engine build

| Component | License | Role |
| --- | --- | --- |
| **mimalloc** — Microsoft, <https://github.com/microsoft/mimalloc> (`v3.3`) | MIT | Default unmanaged allocator behind `IAllocator`. Shipped as the native library under [`lib/win-x64/`](lib/win-x64/) and [`lib/linux-x64/`](lib/linux-x64/); see the `LICENSE` beside each. |
| **.NET runtime & libraries** — © .NET Foundation and contributors | MIT | The managed runtime the engine ships on. |
| **Inter** — The Inter Project Authors, <https://github.com/rsms/inter> (`v4.1`) | SIL Open Font License 1.1 | UI text (Regular), the typeface the standard package ships for worlds to import. The TTF and its license text are vendored at [`worlds/standard/fonts/`](worlds/standard/fonts/). OFL-1.1 requires the copyright + license notice to travel with the font data and reserves the original font name for unmodified versions. |
| **JetBrains Mono** — The JetBrains Mono Project Authors, <https://github.com/JetBrains/JetBrainsMono> | SIL Open Font License 1.1 | Console / diegetic terminal text (Regular), whose MTSDF glyph atlas the engine generates at run time. The TTF and license text are vendored under [`src/Puck.Text/Assets/Fonts/source/`](src/Puck.Text/Assets/Fonts/source/). Same OFL-1.1 obligations as above. |

**Build-time only (not redistributed):** the DirectX Shader Compiler (DXC), the Vulkan SDK
(LunarG), and CsWin32 (Microsoft, source generator) are used to build Puck but are not shipped;
their compiled outputs (DXIL/SPIR-V, generated interop) are part of Puck's own build. They are
credited in [`ACKNOWLEDGMENTS.md`](ACKNOWLEDGMENTS.md).

---

## Redistributed in the experimental bare-metal target

`experimental/Puck.BareMetal/` vendors additional components. The list below is a summary; the
per-component paths, versions, upstream URLs, and elected-license details are authoritative in
[`experimental/Puck.BareMetal/NOTICE.md`](experimental/Puck.BareMetal/NOTICE.md).

| Component | License | Notes |
| --- | --- | --- |
| **mimalloc** | MIT | Heap allocator, compiled from source into the freestanding link. |
| **mbedTLS** (`3.6.x`) | Apache-2.0 | Elected from mbedTLS's Apache-2.0 / GPL-2.0-or-later dual offer. TLS 1.2 client for the bare-metal HTTPS path. |
| **lwIP** | BSD (2-/3-clause) | IPv4 / `NO_SYS` TCP/IP stack. |
| **AMD register headers** (`amdgpu/include/`, Linux `v6.15`) | MIT | Register offsets/masks and DRM UAPI headers, vendored verbatim. The kernel's GPL `.c` driver logic is **not** vendored (reference-only, clean-roomed). |
| **RADV (Mesa) + musl** | MIT | Built from upstream at the bare-metal target, not checked into the tree. |
| **AMD GPU firmware (Van Gogh)** | **Proprietary — redistributable, binary-only** | See below. |

### ⚠ AMD GPU firmware — not open source

The signed Van Gogh microcode under `experimental/Puck.BareMetal/amdgpu/firmware/` is **AMD
proprietary software licensed for redistribution in unmodified binary form only** (see
[`LICENSE.amdgpu`](experimental/Puck.BareMetal/amdgpu/firmware/LICENSE.amdgpu)). It is *not*
copyleft — so it does not affect the engine's own licensing — but it is *not* a permissive open-
source license either, and it carries conditions that must be honored on redistribution:

- **Binary only, unmodified** — no reverse engineering, decompilation, or disassembly.
- **Pass-along** — the copyright notice, permission notice, and disclaimers must be reproduced
  alongside the binaries (they are, in `LICENSE.amdgpu`, carried next to the `.bin` files).
- **U.S. export control** — the firmware is subject to U.S. export law (EAR / ITAR are named in
  the notice). Anyone redistributing bare-metal binaries internationally must comply.
- **Liability** is capped at US$10 and warranties are disclaimed.

> **For an attorney, before shipping bare-metal builds commercially or across borders:** confirm
> the export-control posture for the AMD firmware (and, separately, for the mbedTLS cryptography).
> These are redistribution conditions; they do not affect the engine's own license.

---

## Derived code

`experimental/Puck.BareMetal/runtime/` (ByteTerrace's freestanding .NET core module) contains
portions **derived from dotnet/runtime** — the NativeAOT runtime ABI it must match and minimal
`System.*` type shapes. dotnet/runtime is © .NET Foundation and contributors, **MIT**. Details in
[`experimental/Puck.BareMetal/NOTICE.md`](experimental/Puck.BareMetal/NOTICE.md).

Portions of the Steam Deck controller support and Steam Input environment rules are **adapted from
Simple DirectMedia Layer (SDL)** (<https://github.com/libsdl-org/SDL>), **zlib**. Each adapted file
carries the full zlib notice and marks itself as an altered version:

- [`src/Puck.Input/Devices/SteamDeckController.cs`](src/Puck.Input/Devices/SteamDeckController.cs)
  and [`src/Puck.Input/Devices/SteamDeckReport.cs`](src/Puck.Input/Devices/SteamDeckReport.cs) —
  report layout, button bits, axis scales, lizard-mode release, watchdog and rumble command adapted
  from SDL's `SDL_hidapi_steamdeck.c` and `controller_structs.h` (© 2023 Max Maisel, © 1997-2026
  Sam Lantinga).
- [`src/Puck.Platform.Linux/Gamepad/SteamInputEnvironment.cs`](src/Puck.Platform.Linux/Gamepad/SteamInputEnvironment.cs) —
  Steam device-ignore and virtual-gamepad rules adapted from SDL's `SDL_gamepad.c`, `SDL_joystick.c`, `SDL_hints.c` and
  `SDL_steam_virtual_gamepad.c` (© 1997-2026 Sam Lantinga).
