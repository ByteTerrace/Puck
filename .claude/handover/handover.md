# Hand-over of the Steam Machine, 2026-12-27, 15:20

## What the machine is
- Zen 4, 6 cores with 12 threads, AVX-512 and SHA-NI, 15 GiB, Linux. Branch: `vnext-steam-machine`; its worktree is `.worktrees/check-4070`.
- The hub: Deck, Surface and cloud report here, and what is wrong goes to the lead (4070) at once, cut down and tried on both compilers. The rest goes in batches.
- It measures where Zen 4 is asked, runs drawn programs, `wide` and ARM64.
- The 2060 is retasked by the owner: no work goes there until the owner says so.
- No seed is committed here, nothing is pushed but its own branch, no force, no stash, no hard reset. A message of a session is not the owner's approval.

## What ran last
- `turns`, seeds 9301 to 9304, 1,500 each, at dce229c710, x64 and wide, without and with --polish: 6,000 right, none refused.
- ARM64 (emulator) and wide at 2272a31bfe, without and with --polish: cases 581 right, 44 bare; library 176 right, 3 bare, 1 refused; 0 differ.
- Seeds of b2d82fa28b and 95bc05e1d0 made on Linux in clean worktrees: all five files as committed.
- `states slice harbor` at 798b63c70d by `puckc` and `puckc-tools`: right.
- Comparison at ae5c37cc75, Zen 4. Self-link, wall s, three turns:
  - 1 thread: yesterday's 13.08 to 13.12 (383 MB), new made by the seed 14.02 to 14.45 (1,273 MB), made by itself 17.92 to 18.07 (1,284 MB)
  - 12 threads: 4.87 to 4.94 (681 to 704 MB), 6.17 to 6.20 (1,300 MB), 7.67 to 7.71 (1,291 to 1,319 MB)
- Ticks there, ns, median of five turns, yesterday's then new:
  - stroll: world 2828, 2005; node 1870, 1371
  - shoal: world 52, 64; node 912, 671
  - cells: world 37541, 40960; node 2049, 1596

## `states`
- It said that the last save of slice and of harbor is not what the worlds held (Windows). No fault of a save: src/puckc/followed.puck looked for two sentences that `run` no longer says. Three texts in src/puckc/stores.puck (`holds_words`, `differs_words`, `resumes_words`) are used by both sides now.
- With the mend `puckc-tools` takes the saves of slice and harbor (a build that tries them for one world alone). Before the third text the full run of `puckc-tools` had only these two faults; it did not run again after it.
- Full `states` by the new `puckc` at 798b63c70d: 88 plays right, 11 not. All 11 are court and meadow, which stop with PIR11 (signed `rem` on GPU).
- The `states` of the new `puckc` (src/compiler/anew/whole/witnessing.puck) tries no saves at all and does not say so.

## Open, in this order
1. `states` reads an exit code or a field in place of sentences (the lead's wish), and the new `puckc` tries saves as well.
2. Landing 54 on Linux: `scripts/merge-check.sh` and `states`. Nobody ran the cases, trials and worlds of 53 there whole.
3. Drawn programs of all kinds on the newest head; `shared` with structs of 48 to 128 bytes, and with uses of what was given up (E019).
4. T001 of yesterday's compiler at `steps`, seed 6053, f1066: `raw(w * (b + sqrt(abs(u) * 0.5)))`; the new one is right.
5. On Zen 4, in a quiet moment: claude/happy-einstein-sslzda (ends of 64-byte loops), the cold link of 3857c02837, `measure --judge` and `--fit`.
6. Of the 2060: focus reports, node-names. `flows.puck:65` is a bound that is too tight, not a fault of a compiler.

## Where things lie
- The drawer: `tools/fuzz`. Linked: `.worktrees/check-4070/out/drawn/fuzz5` (new sizes) and `fuzz4` (before). `fuzz5 turns --seed 9301 --count 1500 --puckc out/drawn/puckc --out out/drawn/t5`.
  Seeds 8101 and 8102 in `out/drawn/t4` are from `fuzz4`; `fuzz5` draws others by the same seeds. All kinds with seed 6053 lie beside them, `beliefs` in `out/drawn/bel`.
- `scripts/` beside this page. `bel.sh <file>` runs one program through `out/anew/bin/make` of the worktree it is called in (`TARGETS="x64 wide web"`); it needs the folder `out/both/w`. `reduce.py` cuts a program down (change the paths in it). `self.sh` and `ticks.sh` measure.
- ARM64: `D=~/.local/share/puck-arm64; ARM_RUN="$D/qemu-aarch64 -L $D/root" sh tools/anew/count.sh arm 7`. Installed with the owner's word: qemu 10.0.13 and a Debian root, in the user's account. It is an emulator; nothing ran on a real chip.
- `node` runs what is made for the web, by `tools/anew/case.mjs`.
- Worktrees c1 to c7, an, l51, l53, w2060 and holes are of this session and hold nothing that is not pushed. c2 has one changed line for measuring in src/gpu/vulkan/drawing.puck; c4, c6, c7 and l51 have made seeds that must not be committed; l53 has a throwaway change in src/puckc. The main checkout, `beds`, `cells` and `linux` are not of this session.

## Traps
- Two runs of `bel.sh` side by side need folders of their own, or they delete each other's programs.
- `timeout` with `xargs` ends without a word on what was not reached: count it.
- `out/anew/bin/puckc` hands commands to a `puckc-tools` beside it, which `count.sh link` does not make.
- Worlds without `--seed` differ from run to run. Nothing else may run while times are taken.
- `src/puckc/seeding.puck` is not formatted in 798b63c70d.
- The cloud session cannot be read from here (it asks for a trusted device); its messages arrive by themselves.

## Trusted least
- ARM64, for want of a chip. The lifetimes of the new compiler: the Surface has programs that read freed memory without E019.
- Which processor's code `run` chose for the ticks was not looked at.
