---
name: gaming-bricks
description: >-
  Use when modifying GB/GBC/GBA/NES emulation cores (HGB, AGB, HGD),
  Post/co-sim, snapshots, native cartridge compilers (Forge), or boot firmware.
  Not for general World hosting (puck-world).
---

# Gaming Bricks (emulators, cartridges, firmware)

## Current terrain

| Area | Primary owners |
|---|---|
| GB / GBC core | `Puck.HumbleGamingBrick` (SM83, PPU, APU, `ConsoleModelExtensions`); [HGB manual](../../../docs/emulation/hgb/README.md). |
| GBA core & firmware | `Puck.AdvancedGamingBrick` (`AgbMachineOptions`, freestanding C11/ARM firmware); [AGB manual](../../../docs/emulation/agb/README.md). |
| NES / Famicom core | `Puck.HumbleGamingDeck`; [HGD manual](../../../docs/emulation/hgd/README.md). |
| Hosting & staging | `WorldMachineHost` and machine contracts; [machine hosting](../../../docs/emulation/shared/machine-hosting.md). |
| Native cartridges & boot ROMs | `Puck.GamingBricks.Forge`, `Puck.GamingBricks.Transpiler`, per-target Forge compilers; see [cartridges and firmware](references/rom-forge.md). |

## Hardware & oracle hazards

- **Cycle ordering:** Drive emulated state solely from integer clocks and explicit inputs, preserving order across CPU steps, PPU edges, APU events, and cable transfers. Validate idle fast paths against single-stepping with `ComponentClock` `absorbsQuietStretches` disabled; any ticked cycle invalidates retained clock agreements.
- **Snapshots & forks:** Snapshots must carry behavioral options and all state needed to resume (trace write, load, fork, and linked cable state together; fast boot still retains firmware identity and runtime services).
- **Co-sim oracle normalization:** External emulators are evidence, not ground truth. Normalize mGBA/ares traces first (compare per-instruction cycle deltas; Puck's exposed ARM PC is 4 bytes ahead; direct boot differs from BIOS boot). Confirm a co-sim trace actually reaches post-boot behavior before trusting a pass, and test both linked and unlinked cable paths.
- **SameBoy fetcher skew (`ObjectFetchDot`):** Tick the object fetcher before the pixel pop. From the second background tile onward, `ObjectFetchDot` allows the high-data-byte address dot once the first push lands while keeping the read-dot threshold on the first fetch. This reconciles SameBoy advancing its fetcher post-pop so object stalls remain dot-exact (including `intr_2_mode0_timing_sprites`).

## Verify

```text
dotnet run --project src/Puck.HumbleGamingBrick.Post -c Release -- --filter <stage>
dotnet run --project src/Puck.AdvancedGamingBrick.Post -c Release -- --tier A
```

For GB co-simulation pass `--cosim <rom> --sameboy <sb-trace.exe> --boot <dir>|puck`. See [Post and conformance](../../../docs/emulation/hgb/post-and-conformance.md), [Post README](../../../src/Puck.HumbleGamingBrick.Post/README.md), [emulation manual](../../../docs/emulation/README.md), and [cartridges and firmware](references/rom-forge.md). Inspect hosted frames/faults live with `machine.state`.

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [puck-world](../puck-world/SKILL.md) | Hosted machine screens, control routing, and audio/recording (`references/media-and-platform.md`). |
| [puck-dsl](../puck-dsl/SKILL.md) | Shared `.puck` parser, printer, and diagnostics. |
| [world-operator](../world-operator/SKILL.md) | Booting Worlds and running live `machine.state` / `forge.*` commands. |
