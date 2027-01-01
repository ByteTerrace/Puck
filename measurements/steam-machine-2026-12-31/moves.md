# Why a move downwards is slower in lanes of 64 bytes

Core 0 of the Steam Machine (Zen 4), compiler of `vnext-0.0.1` at 42b5047f5e, cycles a call, middle of three, from
[these rows](moves/rows.txt). Each call moves, stores or reads 4,096 bytes. `--fit-l1` keeps them in the first cache. The
places are counted from the start of a line of 64 bytes. The workloads are [`Ends`](moves/ends.puck) and
[`MoveParts`](moves/moveparts.puck), the code is [for ISA 2](moves/code-upper.txt) and
[for the baseline](moves/code-baseline.txt).

    puckc measure Ends measurements/steam-machine-2026-12-31/moves/ends.puck --fit-l1 [--isa baseline]

| Workload | ISA 2 | Baseline |
|---|---|---|
| `down_to0_from64` | 123 | 130 | 
| `down_to0_from32` | 124 | 129 | 
| `down_to0_from1` | 185 | 134 | 
| `down_to1_from64` | 168 | 168 | 
| `down_to1_from65` | 185 | 173 | 
| `up_to64_from0` | 126 | 213 | 
| `up_to64_from1` | 163 | 216 | 
| `up_to1_from0` | 242 | 295 | 
| `apart_to0_from6144` | 127 | 126 | 
| `apart_to0_from6145` | 188 | 133 | 
| `folds_from0` | 75 | 134 | 
| `folds_from1` | 125 | 139 | 
| `fills_to0` | 129 | 132 | 
| `fills_to1` | 182 | 182 | 

- The processor stores 64 bytes in two cycles either way, as one store of 64 or two of 32. So 4,096 bytes take 128 cycles
  with both ends at a line, and the wider lanes win nothing.
- A load of 64 bytes that crosses a line takes about 0.8 cycles more. From any place that is no multiple of 32 each of
  them crosses, and of the loads of 32 bytes each second one, at less than 0.1 cycles each.
- It is no matter of the overlap: `apart_to0_from6145` has 2 KiB between the ends and shows the same.
- A store that crosses costs the same in both widths, about 50 cycles a call.
- Upwards, the baseline loop has four instructions more a turn for its address, which 128 turns feel more than 64.
