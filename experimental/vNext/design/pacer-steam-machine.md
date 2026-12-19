# The pacer, measured on the Steam Machine

A rough note of 2026-12-19, so that nothing here is measured twice. Not a design. SteamOS, KWin with XWayland, RADV NAVI33, a fixed 2560 x 1440 panel.
Scripts, logs and traces: `puck-evidence/pacer-steam-2026-12-19` on that machine, with a README.

## Skipped starts near presents 13 to 15: the cause

Twelve starts under nested gamescope at 3e222584a7, each present and first pixel written down. In 3 of 12 (gs1, gs2, gs9):

| | start | first pixel |
|---|---|---|
| present 1 | 0.00 ms | 18.66 |
| present 2 | 16.71 | 35.34 |
| present 3, the first on the grid | **27.01** | **52.02**, 25.0 ms after its start with a lead of 8.4 |

- Present 1 missed the first refresh and took the second, so present 2 took the third. When present 1's pixel is known the pacer locks: it takes
  the first start on the grid at least half a cycle after the last (`next_start`, `src/gpu/pacer.puck`). That start aims at 35.36 ms, the refresh
  present 2 already holds. Two frames for one refresh: the queue is one too deep from there.
- Nothing judges it before present 11 (`settle_frames` is 8, and a lock adds one), and a report comes some two presents later. So the start is skipped at 13.
- In the other nine, present 1's pixel came 6.5 to 13.6 ms after its start, less than a cycle, and no queue formed.
- `gpu-linux/gamescope` also skips at 101, after the resize at 90: one case seen, the cause there not traced. At 255, once, a frame that
  had started on time was shown 33.4 ms after the one before; what held it is not known.
- Counts, ten runs each of `gpu-linux/gamescope`: 1f472d2ab7 skipped in 4 (13, 13, 13, 101), c3d92e62fc in 3 (13, 13, 255). `gpu-linux/present` under KWin: none.

**A second fault in the same three starts.** Gamescope then showed presents 3 and 4 at one refresh (52.02 ms both). The check takes an interval of 0 as one cycle
off (`off_grid`, k >= 1), and first pixels, the best clock, are dropped until the swapchain is rebuilt.

**An idea, not tried.** Under FIFO, when present n was seen at T, present m > n cannot be seen before T + (m - n) cycles. A start whose
refresh is earlier than that aims at one already taken: move it on by whole cycles. Where the queue is right the rule changes nothing; here it puts present 3's
start at 43.7 ms, and no refresh repeats. It needs the anchor's present number beside its time, guarded by the newest, which is also what defect 4 below lacks.

## The rate and the phase under KWin

- The panel: 16.6806 ms a refresh, every vblank within 9 us of that. RandR's mode, which the pacer uses: 16.6910 ms, 0.062 % long.
- With no clock the starts drift 10.4 us a frame, and one refresh in some 1,600, 27 s, shows the frame before it. Seen in full screen, where the kernel's crtc
  holds the game's own images: 8 such refreshes in two runs of 120 s, 1,564 to 1,639 refreshes apart. `frames:` says 0 late, since it measures by the same cycle.
- present_wait2's returns come about 10.7 ms after the vblank, spread over some 3 ms. 1,024 of 3,819 consecutive intervals were over the tolerance, so the
  clock is dropped within 2 to 24 presents. Their middle keeps step with the panel.

| Source of the rate | Desktop | Nested gamescope | Steam's sniper container, in either |
|---|---|---|---|
| `DRM_IOCTL_MODE_GETCRTC` on `/dev/dri/card0`, clock over totals | 59.95055 Hz | the same | the same |
| EDID in `/sys/class/drm`: the preferred mode, not the one in use | 59.95055 | the same | the same |
| `wl_output` | 59.951 | 60.000, wrong | as outside it |
| RandR | 59.91, wrong | 59.86, wrong | as outside it |

- `card0` opens by the seat's ACL, with no DRM master. `DRM_IOCTL_WAIT_VBLANK` with a relative sequence of 0 gives the last vblank's number and time at once: 8 us a call at
  the median, 21 at most. Right after a refresh its time may lie up to 0.3 ms ahead of the clock.
- The window's connector: XWayland names its output as the kernel names the connector (`HDMI-A-1`). Nested gamescope says `gamescope`, which is none.
- Not known: real Gaming Mode, a second monitor, NVIDIA, a user without the ACL, a display whose rate varies.

## Codex's eight defects of 2026-12-18, by reading 3e222584a7

1. `observe` may wait on a replaced swapchain: 3e222584a7 no longer observes while a build runs; frame.md keeps the pending-chain wait open.
2. A stale measured cycle after a failed clock or a new mode: stands. With the kernel's rate the measure is needed less.
3. The eighth replacement frame is judged: stands, off by one in `switch_to`.
4. An older report may undo a newer judgment: stands.
5. Both medians may pick an outlier among equals: stands.
6. Measured cycles under 2 ms are dropped, where 1 ms is allowed: stands.
7. The lead may exceed a shortened cycle: stands.
8. The `frames:` line says `n - 2` bounds the queue where `n - 1` does: stands.

## Boundary of a law

`gpu-linux/present` failed once in ten on the old tip: frame 8 took 25.04 ms. The first start on the grid may come up to 1.5 cycles after the last by design, and the
law's bound for a missed refresh is 1.5 cycles.
