# GBA capabilities and gaps

This index summarizes the native GBA core. Follow each subsystem link for
hardware details, sources, and diagnostic procedures.

## Implemented capabilities

| Area | Capability | Evidence surface |
|---|---|---|
| CPU and bus | ARM/Thumb execution, pipeline-visible open bus, Game Pak prefetch, WAITCNT mirror timing, multiply early termination | smoke vectors, jsmolka, FuzzARM, cycle diagnostics |
| DMA | channel-local latches, start latency, count/source/destination latching, forced non-sequential fetch, video-capture timing | `--oracle`, mGBA suite |
| Timers and IRQ | per-cycle prescalers, cascade, overflow/reload/IRQ latency, IE/IF/IME synchronization, HALT and STOP distinction | `--oracle`, mGBA suite |
| PPU | scanline rendering, OBJ cycle budget and dropout, affine reference latches, windows, blending, HBlank raster effects | render hashes, mGBA suite |
| APU | DMG-derived PSG channels, Direct Sound ring/playing-buffer model, FIFO DMA threshold, narrow writes, deterministic integer samples | `--oracle`, audio inspection |
| Cartridge | EEPROM, SRAM, Flash, save overrides, RTC, undersized-image validation | jsmolka save stages, save round trip |
| Determinism | full mid-frame snapshot/restore/fork, section-localized hash divergence | Tier A state and fork stages, `--hash-divergence` |
| Link | Normal and multiplayer SIO, cable identity and partner state, deterministic multi-console session | Tier C `link-replay` and `link-churn` |
| Time travel | machine-neutral rewind (keyframe plus deterministic replay, no delta encode) and two-instance runahead at the host layer; no console verb exposes either yet | `queued-host-time-travel` (Tier A, both batteries), `MachineTimeTravel<TInput>` (`src/Puck.Machines`) |

## Accuracy work

Each item below is open. The evidence column names what must exist before the
item is built or the current model is changed.

| Item | Effort | Required evidence |
|---|---:|---|
| Cycle-exact DMA/CPU bus arbitration and pipeline phase | L | isolate remaining Timing, count-up, and Misc rows with hardware or independent-oracle probes |
| Long-multiply carry flag on Booth termination | S–M | focused flag-result ROM and independent reference |
| Prefetch-disabled timing anomaly | S–M | WAITCNT-bit-14 micro-ROM |
| Fast-EWRAM waitstate register | M | hardware timing probe |
| Mosaic source sampling | S–M | vertical and affine mosaic ROM |
| Window coordinate clamping | S | hardware result for inverted and out-of-range bounds |
| Blend edge rules | S–M | semi-transparent OBJ, brightness, and self-blend probes |
| VRAM/OAM access-conflict waitstates | M | cycle-counted access ROMs |
| Per-dot PPU and VRAM fetch open bus | XL | games or hardware tests that require mid-scanline state |
| Exact Direct Sound level and SOUNDBIAS model | M | captured hardware amplitude and PWM behavior |
| Band-limited presentation resampling | L | audible-quality requirement; deterministic integer core remains unchanged |
| GPIO gyro sensor (rumble, solar and tilt are implemented) | M | recordable command design plus a device protocol test |
| Undersized-ROM mirroring | S | cartridge-size and open-bus probe |
| Software fast memory | M | profile against the current region dispatcher |
| Cached interpreter | L–XL | profile and parity prototype |
| Full rollback protocol | L–XL | product requirement beyond the existing snapshot and link substrate |

## Deliberate exclusions

- A floating-point MP2K high-quality mixer inside emulated state.
- Heuristic per-game idle-loop skipping.
- Threaded PPU/APU execution that changes event ordering.
- A JIT or GPU-side PPU without a demonstrated product requirement and parity
  plan.
- Peripheral families with no supported content path, such as e-Reader and
  Play-Yan.

## Probe interpretation

The `--oracle` measurement rows can differ from published corpus values because
probe setup, BIOS path, or stop condition differs. Treat `dma/start-delay`,
`dma/force-nseq`, HALTCNT-exit, timer, and IRQ-dispatch differences as
reproduction tasks until the exact source ROM shape is matched. Do not retune a
model that agrees with an independent emulator merely to match a summary number.
