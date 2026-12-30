# Puck against C# on the Deck

Steam Deck, Zen 2, 2026-12-30. Puck of landing 154 (15367f75a5), baseline code, linked by its own seed. C# with .NET SDK 11.0.101,
runtime 11.0.1, JIT. NativeAOT is not here: it needs a linker of C, and the Deck has none. Raw rows, counters and the two programs
that made the tables are in [rivals](rivals).

## What it comes to

**The way that the README pins C# is wrong for the JIT.** With the whole process on one core, the thread that compiles has to share
it with the row. What a row then measures hangs on when it was compiled. The same row, medians of three runs, in ns:

| Row | C# on core 2 | C# on cores 2 and 4 |
|---|---|---|
| `map_miss` 512 | 23.6 | 2.82 |
| `map_insert` 512 | 87.6 | 14.1 |
| `big_product` 4096bit | 55826 | 6424 |
| `big_from_text` 4096bit | 92335 | 15916 |
| `find` 16KiB | 0.0667 | 0.0259 |
| `list_pop` 16KiB | 9.10 | 2.57 |

On one core `find` 16KiB says that Puck is 9 percent ahead. It is 1.7 to 2.4 times behind. Everything below is against C# on two cores.
Every number of C# from a run that was pinned to one core has to be taken again, those of the other machine too if it was pinned so.

Rows where Puck is more than 20 percent behind, and the rest of the maps and `find`. Three runs of each; least and greatest are the
least repeat and the greatest median. In no row do the medians of the two overlap.

| Row | Puck least / middle / greatest | C# least / middle / greatest | Puck : C# | Verdict |
|---|---|---|---|---|
| `map_remove` 512 | 18.69 / 18.88 / 19.44 | 5.208 / 5.222 / 5.245 | 3.61 | LIBRARY |
| `map_remove` 32768 | 45.85 / 45.93 / 46.63 | 13.60 / 13.71 / 13.97 | 3.34 | LIBRARY |
| `map_remove` 2097152 | 216.6 / 216.9 / 216.9 | 81.83 / 82.21 / 82.58 | 2.63 | LIBRARY |
| `map_find` 512 | 9.359 / 9.500 / 9.693 | 3.838 / 3.842 / 3.855 | 2.47 | BACK END, then LIBRARY |
| `map_find` 32768 | 19.07 / 19.11 / 19.23 | 12.91 / 13.05 / 13.25 | 1.46 | BACK END, then LIBRARY |
| `map_find` 2097152 | 118.6 / 118.7 / 118.8 | 68.06 / 68.53 / 68.68 | 1.73 | BACK END, then LIBRARY |
| `map_miss` 512 | 5.867 / 6.084 / 6.349 | 2.813 / 2.821 / 2.823 | 2.15 | BACK END, then LIBRARY |
| `map_miss` 32768 | 18.47 / 18.61 / 18.74 | 14.48 / 14.80 / 14.95 | 1.25 | BACK END, then LIBRARY |
| `map_miss` 2097152 | 66.01 / 66.45 / 67.01 | 56.56 / 56.73 / 56.79 | 1.17 | as above |
| `map_insert` 512 | 18.80 / 19.64 / 20.15 | 14.01 / 14.11 / 14.13 | 1.39 | UNFAIR |
| `map_insert` 32768 | 50.78 / 50.98 / 51.13 | 37.73 / 41.80 / 41.83 | 1.21 | UNFAIR |
| `map_insert` 2097152 | 102.8 / 103.4 / 103.6 | 102.0 / 106.5 / 107.9 | 0.97 | UNFAIR |
| `find` 16KiB | 0.0610 / 0.0613 / 0.0614 | 0.0253 / 0.0259 / 0.0367 | 2.36 | BACK END and LIBRARY |
| `find` 1MiB | 0.0882 / 0.0884 / 0.0889 | 0.0574 / 0.0580 / 0.0607 | 1.52 | BACK END and LIBRARY |
| `find` 64MiB | 0.1088 / 0.1089 / 0.1090 | 0.0922 / 0.0931 / 0.0943 | 1.16 | BACK END and LIBRARY |
| `sha256` 16KiB | 0.8427 / 0.8429 / 0.8695 | 0.6154 / 0.6164 / 0.6167 | 1.36 | LIBRARY and BACK END; C# is native code |
| `sha256` 1MiB | 0.8386 / 0.8389 / 0.8431 | 0.5796 / 0.5799 / 0.5802 | 1.44 | the same |
| `sha256` 64MiB | 0.8388 / 0.8391 / 0.8457 | 0.5791 / 0.5793 / 0.5796 | 1.44 | the same |

`list_append` 64MiB is 1.19 and stays under the line. In every other row Puck is ahead; all 63 are in
[the table](rivals/table-two-cores.txt), in ten-thousandths of a nanosecond. All digests agree in all runs.

## A. Is it fair

Read side by side in `puck/rivals.puck` and `csharp/rivals.cs`. The harness is alike: a row warms (Puck 0.2 s, C# 0.5 s), then seven
repeats of at least 0.2 s, each call through a pointer or a delegate, inputs made outside of the timed part.

- **`map_find`, `map_miss`: the same question to two tables.** Same keys in the same order, one lookup a key. Both check bounds.
  The listing of the JIT shows the hash of `Dictionary`: the key xor its own high half, no seed. Puck multiplies to 128 bits with a
  seed drawn for each table and folds with `crc32`. Puck buys protection against keys chosen by a stranger, and C# has none here.
- **`map_remove`: not the same work.** `Dictionary.Remove` unlinks an entry and puts its place in a free list. `swap_remove` keeps the
  entries dense: it closes the gap in the index, moves the last entry, hashes that one's key and searches the index a second time.
  The row is fair as "remove a key", and it is the price of the dense list.
- **`map_insert`: set apart.** Puck gives the old table back inside the timed part and grows out of a heap. C# drops the old one and
  leaves it to the collector. Both grow from empty.
- **`find`: alike.** An 8-byte pattern that stands only at the very end, in a text of 16 letters. Puck looks for the first and the
  middle byte, `IndexOf` for the first and the last (it moves on if the two are equal), both 32 bytes at a time.
- **`sha256`: Puck's code against native code.** `perf` puts the time of the row in `libcrypto.so.3`, OpenSSL. The row written in C# is
  `sha256_software`, and there Puck takes 0.75 of the time. C# has no row of its own with the SHA instructions.
- **Rows where Puck is ahead and that are not alike:** `sort_*` (radix with room of its own against introsort in place), all big numbers
  (`BigInteger` makes a new number for each result), `crc32` (C# has only the textbook loop). They say nothing about code.
- **`list_append`:** Puck gives the list back in the timed part, C# does not.

## B. How it was measured

- Core 2, other thread 3; for the second set the threads of the runtime could also use core 4. `amd-pstate-epp`, governor `powersave`,
  preference `balance_performance`, on mains power. The clock was read each second, 3.50 GHz in nearly all of the first set.
- The other thread of core 2 was busy for 0 or 1 hundredths in 799 of 808 seconds of the first set and in 565 of 574 of the second.
- **A gap in the second set:** the watcher read cores 2 and 3 only, and C# also ran on core 4. So C# ran a fourth time with both cores
  watched ([core 2](rivals/watch-core2.txt), [core 4](rivals/watch-core4.txt)): it moves between the two, and in the seconds that I
  looked at the one at work is at 3.44 to 3.50 GHz with its other thread at 0 to 5 hundredths. The
  [fourth run](rivals/csharp-two-cores4.txt) in place of the first changes no row above by more than 3 percent but `find`.
- First set: Puck, C#, Puck, C#, C#, Puck. Second set: C#, C#, Puck, C#. The fourth run of Puck is
  [kept](rivals/puck4.txt) and is not in the table.
- **Is the JIT warm?** On two cores, yes for the maps: three runs lie within 3 percent in `map_find` and `map_remove`, and the
  listing gives the last code of `FindValue`, `Remove` and `IndexOf` as Tier1. **`find` 16KiB of C# has two speeds:** 0.0259 and
  0.0257 in two runs, 0.0367 and 0.0356 in the other two. `find` 1MiB was 0.0726 when the row ran alone. I did not find out why.
  Puck is behind each of them, by 1.7 to 2.4 times at 16KiB and by 1.2 to 1.5 at 1MiB.
- Without the code that the runtime brings ready-made (`DOTNET_ReadyToRun=0`, one core) `find` 16KiB takes 0.4647: again code that
  was not compiled in time.
- **Large pages:** both programs get them for the large tables, Puck 138 MiB and C# 172 MiB. That is no cause.

## C. The rows one by one

Counters from `perf stat`, user code only, over the seconds in which one size ran; for each operation:

| | instructions | cycles | wrong branches | misses of L1 |
|---|---|---|---|---|
| `map_find` 512, Puck | 119 | 33 | 0.06 | 0.01 |
| `map_find` 512, C# | 51 | 13.5 | 0.00 | 0.02 |
| `map_find` 32768, Puck | 118 | 66 | 0.47 | 2.9 |
| `map_find` 32768, C# | 52 | 45 | 0.47 | 3.6 |
| `map_find` 2097152, Puck | 119 | 417 | 0.49 | 3.0 |
| `map_find` 2097152, C# | 51 | 240 | 0.38 | 3.3 |
| `sha256`, a block of 64 bytes, Puck | 529 | 187 | 0 | |
| `sha256`, a block of 64 bytes, C# | 170 | 129 | 0 | |

### `map_find`, `map_miss`: BACK END, then LIBRARY

Puck does not miss more and does not guess worse. It runs 2.3 times the instructions. 84.5 percent of the time is in `Maps.place_of`, one function of
346 bytes. A key found in its first slot takes about 90 instructions of it. After the key was compared, C# is done; Puck is not:

```
C#                                     Puck
cmp  [r13+8],r15                       cmp   rax,r9
jne  next                              sete cl ; movzx ecx,cl ; test ecx,ecx
lea  rax,[r13+0x10]                    mov   [rbp-0x28],rax ; mov eax,0 ; cmovne rsi,rax
                                       mov   rax,[rbp-0x28] ; mov [rbp-0x28],rax ; mov eax,0
                                       cmove rdi,rax ; mov rax,[rbp-0x28]
                                       cmp   rax,r9 ; setne r9b ; movzx r9d,r9b ; and r8d,r9d
                                       jmp ; test r8d,r8d ; jne ; jmp ; test ecx,ecx ; je
```

- BACK END: the leaving of the loop is made into values (found, go on, which word) that are joined and tested again behind it. The
  same comparison is made twice, and the key goes to the frame and back three times for want of a register. This is the join of the
  arms that the Steam Machine found in `map_miss` and `list_append`.
- LIBRARY: the seeded hash is `movabs`, `mulx`, `crc32`, two shifts and two `xor`; C# has a shift and a `xor`. The slot comes by
  `lzcnt` and `shrx`, C# has two `imul`. I did not measure the hash alone.
- 2097152: why the same number of misses costs more is a conclusion and not measured: a window of the processor holds half as many
  lookups if each has twice the instructions, so fewer misses wait side by side.

### `map_remove`: LIBRARY

In the profile over all sizes `run_remove` has 53.5 percent, the rest is the refill outside of the timed part. Of it 14.8 are the wait for
the slot of the **moved** entry, in the second search, against 14.4 for the slot and the entry of the key itself. So more than a
quarter of the row is the renumbering. A layout that finds the slot of the last entry without a search would take it away; what that
costs elsewhere is a question for the design. The code has the same shape as in `map_find` twice over.

### `map_insert`: UNFAIR

68.2 percent in `fill_map`, 18.5 in `Indexes.rehash`, 3.9 in `Bytes.copy`, 3.3 in `Growable.reserve_index`, 2.5 in the heap. C# has
8 percent in the runtime and 11 in libc. At 2097152 the two are level.

### `find`: BACK END and LIBRARY

The blocks themselves are level: 11 instructions for 32 bytes in Puck, 9 in C#. The difference is what follows a place where both
bytes agree, about one in 256 places in this text.

- BACK END: the mask of the block already holds the place (`tzcnt edi,esi` is there), and yet a loop byte by byte compares both
  bytes again, with six `cmov` and `set`, before it leaves. Offsets 344 to 431 of `Rivals.run_find`, about 24 instructions a turn.
- LIBRARY: `Texts.find` then starts a new search one byte on: cuts both views, spreads both bytes over the lanes and reads the same
  block again. C# keeps the mask and clears one bit (`blsr edi,edi`). A program in Puck gets no such mask from `first(...)`.
- With 16KiB both guess all branches right. The rest is instructions: 1.0 for a byte in Puck, 0.45 in C#. In the longer texts
  each such place costs both about one wrong branch, which is why the gap shrinks.

`puckc ask Texts.find` alone does not show this: the function is taken into the row, and the listing came from `puckc profile --code`.

### `sha256`: LIBRARY and BACK END

Both use the SHA instructions, and OpenSSL's have the same steps in the same order. OpenSSL takes 129 cycles for a block, which is
about 32 `sha256rnds2` of 4 cycles one behind the other (the 4 cycles are known and not measured here). Puck takes 187.

- BACK END: `bswap` of a `u32x4` is made word by word: four `pextrd`, four `bswap`, four `pinsrd`, 52 instructions for a block where
  four `pshufb` do. The emitter of x64 has `bswap` for general registers only. The profile puts about 8 percent of the function there.
- LIBRARY: `compress_sha_ni` works out the next four words of the schedule in all 16 turns; the last three or four are never used.
- BACK END: the loop is not unrolled: 27 instructions a turn, 9 of them `movaps`; OpenSSL has 11 or 12.

How the 58 cycles divide among the three is not measured.

### The masked load at the end, which the Steam Machine asked about

`tail.puck` of its page, ten runs on core 2: 2048 words take 173 to 176 ns with the page behind untouched and 172 to 177 with it
touched. Baseline code does not pay for it on Zen 2.

## What our tools did not do

- `puckc loops` counts reasons for a whole program and names no loop or function. For these rows it decides nothing.
- `puckc profile` has no counters. The instructions, misses and wrong branches come from `perf`, which SteamOS brings.
- `puckc profile` cannot choose a part of a run: a row in three sizes is one profile.
- The JIT prints its code on the Deck (`DOTNET_JitDisasm`, `DOTNET_JitStdOutFile`).
