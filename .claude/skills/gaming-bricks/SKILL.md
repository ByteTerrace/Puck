---
name: gaming-bricks
description: "Maps Puck GB, GBC, GBA and NES emulation. Covers CPU, PPU, APU, cables, snapshots, hosted machine clocks and focused Post and co-simulation runs. Cartridges: rom-forge."
---

# Gaming Bricks

| Subject | Owner |
|---|---|
| GB and GBC | `Puck.HumbleGamingBrick`, including SM83, PPU, APU and `ConsoleModelExtensions`. [GB and GBC manual](../../../docs/emulation/hgb/README.md) |
| GBA | `Puck.AdvancedGamingBrick`, with hardware configuration in `AgbMachineOptions`. [GBA manual](../../../docs/emulation/agb/README.md) |
| NES and Famicom | `Puck.HumbleGamingDeck`. [NES manual](../../../docs/emulation/hgd/README.md) |
| Hosting, staging and links | The machine runtime contract and `WorldMachineHost`. [Machine hosting](../../../docs/emulation/shared/machine-hosting.md) |

## Contracts that bite

- Drive emulated state with integer clocks and explicit inputs. Preserve order across a CPU step, PPU edge, APU event and cable exchange. Compare the idle fast path to single steps with `ComponentClock`'s `absorbsQuietStretches` disabled. A ticked cycle invalidates both retained clock agreements.
- Express GB model differences with named capabilities. Keep one core for shared execution. Preserve the synchronous embedding API alongside hosted stepping.
- A snapshot captures the behavioral options and every value needed to resume. Trace write, load, fork and linked state together. A fast boot still carries the selected firmware identity and its runtime services.
- Compare against independent observations at the boundary in question. A CPU co-simulation that stops during boot says little about PPU behavior after boot. For a changed cable bit, exercise a linked partner and the absent case.
- External suites and co-simulators are evidence, never the judge. Normalize mGBA or ares traces first: compare per-instruction cycle deltas; Puck's exposed ARM PC is four bytes ahead; direct boot differs from BIOS boot.
- Tick the object fetcher before the pixel pop. From the second background
  tile onward, `ObjectFetchDot` may treat the high-data-byte address dot as
  ready once the first push has landed; the first fetch retains the read-dot
  threshold. The reason is oracle skew, not hardware: the SameBoy oracle
  advances its fetcher after the pop, so from the line's second tile the
  check-time fetcher state trails it by one step, and the allowance
  reconciles the two while the object stall stays dot-exact against SameBoy,
  including `intr_2_mode0_timing_sprites`. Pop-then-fetch with the allowance
  dropped rests on moving the line onto SameBoy's dots, which was refuted,
  so the allowance stays.

## Run a focused check

```text
dotnet run --project src/Puck.HumbleGamingBrick.Post -c Release -- --filter <stage>
dotnet run --project src/Puck.AdvancedGamingBrick.Post -c Release -- --tier A
```

Use `--cosim <rom>` for the GB co-simulation; it needs `--sameboy <sb-trace.exe>` and `--boot <dir>|puck`. Verify the trace reaches the changed behavior. [Post and conformance](../../../docs/emulation/hgb/post-and-conformance.md) and the [Post README](../../../src/Puck.HumbleGamingBrick.Post/README.md) hold the stages and options. Read `machine.state` for hosted frames and faults. Choose a committed cartridge for reproducible comparisons. [Emulation manual](../../../docs/emulation/README.md)

## Route adjacent work

| Skill | For |
|---|---|
| [rom-forge](../rom-forge/SKILL.md) | Cartridge source, firmware generation and compile cost. |
| [puck-world](../puck-world/SKILL.md) | Machine hosting and control applications. |
| [media](../media/SKILL.md) | Mixing machine output and recording. |
| [verification](../verification/SKILL.md) | Build identity and evidence scope. |
