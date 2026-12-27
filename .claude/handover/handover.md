# Hand-over of the Steam Machine, 2026-12-27, landing 56 (77ddf0e10c)

## What the machine is
- Zen 4, 6 cores with 12 threads, AVX-512 and SHA-NI, 15 GiB, Linux. It measures Zen 4, and runs drawn programs, `wide` and ARM64.
- Branch `vnext-steam-machine`, worktree `.worktrees/check-4070` (local branch `check-4070`). The main checkout has the same branch at 0acd6d313a, 388 commits behind; it is the owner's and was not touched.
- The 2060 is retasked by the owner: no work goes there until the owner says so.

## What ran last, at 77ddf0e10c
- `count.sh link`: `make` and `puckc` link.
- The seed, in a clean checkout, 39 s: puckc a9d84189 and puckc.exe b56ba032, as committed. It leaves puckc.exe with the mode 100755, which git shows as a change.
- t18 and t3188 (`scripts/`): right on x64 and wide, without and with --polish.
- `states` by the new `puckc`, stopped at 590 s: all 116 plays right (29 worlds, four forms), the replays not done. The one replay that it named, slice/strokes as WebAssembly, had just been cut off; `states slice` alone is right.

## Before that
- 6,000 drawn `turns` (seeds 9301 to 9304) at dce229c710, x64 and wide: none wrong.
- ARM64 (emulator) and wide at 2272a31bfe: cases 581 right, 44 bare; library 176 right, 3 bare, 1 refused.
- Comparison at ae5c37cc75, Zen 4. Self-link, 1 thread: yesterday's 13.1 s, 383 MB; new 18.0 s, 1,284 MB. 12 threads: 4.9 s, 7.7 s.
  Own code of a world, ns: stroll 2828, new 2005; shoal 52, 64; cells 37541, 40960. Node: 1870, 1371; 912, 671; 2049, 1596.

## Not run at 77ddf0e10c
- Cases, library, trials, drawn programs, ARM64, wide, any time.

## Where things lie
- Drawn programs: `out/drawn` of this worktree: `t4` (seeds 8101, 8102), `t5` (9301 to 9304), `bel`, all kinds with seed 6053. The drawer is `tools/fuzz`.
- `probes/` beside this page: small programs from the day, most of them variants of faults that are mended. `reduced` and `drawn` hold what was cut down.
- ARM64: `D=~/.local/share/puck-arm64; ARM_RUN="$D/qemu-aarch64 -L $D/root" sh tools/counts/count.sh arm 7`. An emulator, no real chip.

## Traps
- `timeout` around `states` makes the replay that it cuts off look wrong.
- `xargs` under `timeout` ends without a word on what was not reached: count it.
- Worlds without `--seed` differ from run to run. Nothing else may run while times are taken.
