# Why Puck is behind clang in the worst rows

Steam Machine, Zen 4, 2026-12-30. Puck of landing 154 (15367f75a5) and of landing 115 (350ad83873, built the same day), clang
22.1.2 with `-O3 -march=znver4`. The earlier table is [rivals.md](rivals.md), the raw rows of this one are in [rivals-why](rivals-why).

## What it comes to

| Row | Puck : clang | Verdict | Where |
|---|---|---|---|
| `map_miss` 32768 | 2.4 | UNFAIR as a row about code: two different tables | the loop has the shape of the join too |
| `list_pop` 16KiB, 1MiB | 4.6, 3.6 | BACK END | a loop that counts down in memory gets no lanes |
| `list_sum` 16KiB | 1.4 to 2.2 | BACK END | an empty masked load behind the end, and one sum in place of four |
| `crc32`, all sizes | 2.0 | BACK END | `x64/emitlong.puck`: each `u128` goes back to general registers |
| `list_append` 16KiB | 1.7 | BACK END | the join of the arms; the count and the place are read again each turn |
| `big_from_text`, `big_to_text`, `big_product` | 1.3 to 1.7 | BACK END | `carries.puck`: more than two carries at once go through `setb` and `bt` |
| `big_divide` | 1.18 to 1.20 | BACK END | the same inner loop, but one word at a time and with values in the frame |
| `sort_u64_sorted`, against 115 | 1.84, 1.89, 1.26 | LIBRARY | `Sorts.falls_in` now carries the key before, so it gets no lanes |
| `list_sum` 16KiB, against 115 | 1.13 | BACK END | the empty masked load; without it 154 is the faster one |
| `map_miss` 32768, against 115 | 1.01 | decides nothing | the rounds of each landing differ by more than the gap |

**The find:** the last turn of a loop in lanes is a masked load, and it is done also where no word is left. It then reads at the end
of the list. If that page was never touched, the load costs about 55 ns although its mask is empty. It is in every loop with such a
tail, not only in this row.

## B. How it was measured

- Thread 4, 4.82 to 4.84 GHz in each second of the run; driver `amd-pstate-epp`, governor `powersave`, preference
  `balance_performance`. Thread 10, its sibling, was busy for 0.6 percent of the time ([watch.txt](rivals-why/watch.txt)).
  I read sources and listings on other threads meanwhile, with `puckc` on threads 2 and 3 a few times.
- Six rounds, each program once a round, in six different orders ([order.txt](rivals-why/order.txt)). A row is the median of 7 repeats
  of at least 0.2 s. The programs print the least and the median of the 7, not the greatest.
- A pair of clock readings takes 18.0 ns in C++ and 17.8 to 18.1 ns in Puck. It is in the number only where the clock is read around
  each call: `list_pop` and `sort_*`. For `list_pop` 16KiB, a call of 2048 words, it is 0.009 ns a word: 16 percent of clang's
  number, 4 percent of Puck's. Without it the row is about 5.3 and not 4.6. Elsewhere a reading covers about a millisecond.
- Round 1 is slow in many rows of Puck 154 and of clang, and round 4 in many of clang. The greatest numbers below are mostly of these.

Medians of the six rounds, least / greatest, in ns for each operation:

| Row | Puck 154 | Puck 115 | clang |
|---|---|---|---|
| `list_pop` 16KiB | 0.2214 / 0.2672 | 0.2431 / 0.2627 | 0.0534 / 0.0559 |
| `list_pop` 1MiB | 0.2213 / 0.2231 | 0.2204 / 0.2303 | 0.0601 / 0.0666 |
| `list_sum` 16KiB | 0.0639 / 0.0643 | 0.0565 / 0.0603 | 0.0439 / 0.0455 |
| `crc32` 16KiB | 0.1044 / 0.1053 | 0.1046 / 0.1101 | 0.0521 / 0.0560 |
| `crc32` 1MiB | 0.1043 / 0.1051 | 0.1043 / 0.1228 | 0.0521 / 0.0787 |
| `crc32` 64MiB | 0.1065 / 0.1072 | 0.1065 / 0.1072 | 0.0526 / 0.0624 |
| `list_append` 16KiB | 0.9256 / 0.9454 | 0.9628 / 1.0838 | 0.5387 / 0.5626 |
| `big_product` 256bit | 16.45 / 17.34 | 16.87 / 16.98 | 9.949 / 10.77 |
| `big_product` 4096bit | 1830 / 1994 | 1824 / 1924 | 1207 / 1225 |
| `big_product` 8192bit | 5601 / 5817 | 5578 / 5872 | 3727 / 3778 |
| `big_divide` 256bit | 30.87 / 32.48 | 31.83 / 32.45 | 26.19 / 26.64 |
| `big_divide` 4096bit | 861.6 / 911.2 | 1412 / 1424 | 720.2 / 905.6 |
| `big_divide` 16384bit | 11019 / 11575 | 20165 / 20298 | 9213 / 10263 |
| `big_to_text` 256bit | 86.44 / 89.83 | 86.10 / 87.22 | 65.35 / 65.97 |
| `big_to_text` 4096bit | 3767 / 3819 | 3758 / 3959 | 2257 / 2407 |
| `big_to_text` 16384bit | 35293 / 35705 | 50521 / 54950 | 27022 / 28815 |
| `big_from_text` 256bit | 46.16 / 47.03 | 47.47 / 48.93 | 32.04 / 32.72 |
| `big_from_text` 4096bit | 1743 / 1784 | 1746 / 1912 | 1102 / 1202 |
| `big_from_text` 16384bit | 20255 / 20485 | 20315 / 21675 | 12105 / 12843 |
| `sort_u64_sorted` 16KiB | 0.4376 / 0.4426 | 0.2351 / 0.2541 | not the same algorithm |
| `sort_u64_sorted` 1MiB | 0.4176 / 0.4228 | 0.2199 / 0.2375 | not the same algorithm |
| `sort_u64_sorted` 64MiB | 0.3950 / 0.5922 | 0.3201 / 0.3478 | not the same algorithm |
| `map_miss` 32768 | 10.27 / 14.17 | 9.251 / 10.90 | 4.338 / 4.538 |

- `list_sum` 16KiB of clang hangs on what ran before: 0.0295 when the row runs alone, 0.044 behind `list_append`. Puck's is the same both ways.
- `map_miss` 32768 of landing 115 has two rounds at 9.3 and four at 10.3 to 10.9; landing 154 has 10.3 to 10.8 and one 14.2.
  The row says nothing about 115 against 154, so the loss of 12 percent in rivals.md is not shown.

## A. Is it fair

The harness is the same in all three: 0.2 s of warm-up, 7 repeats, inputs made outside of the timed part, equal digests. Differences:

- **Calls.** The README says that every call goes through a pointer. In C++ `offer` is a template, and clang puts the loops into
  `main`. Puck and C# call. That is one call for each run of the whole row, so it counts only in short runs.
- **Instruction sets.** `-march=znver4` and `--isa upper` both give 512-bit lanes, `mulx`, `vpclmulqdq` and `vpternlogq`. Puck's
  program has `adcx` and `adox`, clang's has none.
- **`map_*`: not alike.** As known and not read here, `std::unordered_map` has the identity as its hash and buckets of linked nodes; `Dictionary` has chained
  buckets; Puck hashes by a wide product and `crc32` and probes slots of 8 bytes. The row compares three tables.
- **`sort_*`: not alike.** `std::sort` knows no sorted input. Only Puck against Puck says something here.
- **`list_append`: almost alike.** `vector` doubles from 1 with new, copy and delete. `Growable` doubles from its first capacity
  and grows in place where the heap can. How much of the time that is was not taken apart.
- **`list_pop`, `list_sum`, `crc32`: alike.** By the listings no bound check is left in the loops of Puck. `crc32` folds 64 bytes a turn in both.
- **Big numbers: alike.** `like_puck.h` has the steps, block sizes and thresholds of `BigWords`; I read `multiply`, `divide`,
  `write_*` and `read_*` side by side. Puck checks lengths once for a call and has room of exact size; C++ takes the largest.
- **C#.** `crc32` has only the textbook row. `BigInteger` allocates each result in the timed part, and Puck and C++ do not, so its
  big-number rows are no finding about code.

## C. The rows one by one

### `list_pop`: BACK END

`while c.list.count > 0 { c.list.pop() }`. Shape of the `match` in a loop: no.

```
Puck, one word a turn                  clang, 32 words a turn
add  ecx,-1                            vpaddq zmm0,zmm0,[rdx+r8*8]
mov  [rdi+0x20],ecx                    vpaddq zmm1,zmm1,[rdx+r8*8+0x40]
add  rax,[rsi+8*rcx]                   vpaddq zmm2,zmm2,[rdx+r8*8+0x80]
test ecx,ecx                           vpaddq zmm3,zmm3,[rdx+r8*8+0xc0]
jne                                    add r8,0x20 .. jne
```

Clang stores the end once, behind the loop. Puck stores the count each turn, so the loop stays scalar at about one cycle a word.
What is missing: keep the count in a register, store it behind the loop, and let a loop that counts down have lanes.

### `list_sum` 16KiB: BACK END, two causes

```
Puck, 8 words a turn                   clang, 32 words a turn
vmovdqu64 zmm1,[rdi+rcx*8]             vpaddq zmm0,zmm0,[rcx+rdi*8]
vpaddq zmm0,zmm0,zmm1                  vpaddq zmm1,zmm1,[rcx+rdi*8+0x40]
add rcx,8 / cmp / jb                   vpaddq zmm2,zmm2,[rcx+rdi*8+0x80]
behind the loop, always:               vpaddq zmm3,zmm3,[rcx+rdi*8+0xc0]
bzhi r8,-1,rsi ; kmovq k1,rsi          add rdi,0x20 / cmp / jne
vmovdqu64 zmm1{k1}{z},[rcx]
```

2048 is a multiple of 8, so `k1` is 0 and `rcx` is the end of the list, which here is the start of a page that nobody has touched.
The same binary with one byte of that page written before the row (by a debugger, three runs each, all alike to 0.0002):

| | page untouched | page touched |
|---|---|---|
| Puck 154 | 0.0639 | 0.0371 |
| Puck 115 | 0.0563 | 0.0476 |

A small Puck program ([tail.puck](rivals-why/tail.puck.txt)) shows it alone: 2048 words take 76 ns a call, or 131 ns where the page
behind is untouched; which of the two a run gets changes from run to run (5 of 10 had the slow one). 2047 words took 76 to 77 in the two runs that I read.
So the tail explains the loss against 115, where the loop itself became faster. The rest of the distance to clang, 0.037 against
0.0295, goes with one sum in place of four; that I did not test alone. At 1 MiB the two are equal.
What is missing: jump over the last turn where nothing is left. The mask is made from `lanes.first` in `isellanes.puck`; the loops are
planned in `lanewise.puck`. Whether the baseline code for Zen 2 pays it too is not measured.

### `crc32`: BACK END

99 percent of the time is in `Crcs.over`. For each of the eight products in a turn of 64 bytes:

```
Puck                                   clang
vmovq  xmm14,rdx                       vpclmullqlqdq xmm7,xmm2,xmm4
vmovq  xmm15,r9                        vpclmulhqhqdq xmm2,xmm2,xmm5
vpclmullqlqdq xmm14,xmm14,xmm15        vpternlogq xmm2,xmm7,[rdi+0x50],0x96
vmovq  rdi,xmm14
vpextrq r8,xmm14,1
xor rcx,rdi / xor rsi,r8 / mov [rbp-0x70],rcx
```

A `u128` is two general registers, and each product goes to vector registers and back (`x64/emitlong.puck`, "The product without
carries, by way of two vector registers"). The four sums do not fit and lie in the frame. What is missing: keep a `u128` that only
meets `clmul`, `^`, loads and stores in a vector register. Shape of the `match`: no.

### `list_append`: BACK END

```
Puck, each element                     clang, each element
mov ecx,[r13+0x20]   the count         mov [r15],rbp
mov r8,[r13+0x10]    the place         add r15,8
setb bl / movzx ebx,bl                 mov [rsp+0x138],r15
cmp ecx,[r13+0x18] / jae               add r14,8
mov [r13+0x20],edi                     cmp r14,r13
mov [r8+rcx*8],rsi
xor ecx,ecx / jmp  to the join
join: test ebx,ebx ..
```

Both arms of `push` meet in one join, with the end of the loop as a truth value in `ebx`. **This loop has the shape of the `match` in
a loop**, so that mend should move it. The count and the place are read from memory again for each element.

### Big numbers: BACK END

Where the cycles are: product, 79 percent in `multiply_plainly`; from text, 47 in `add_upper`, 31 in `read_groups`; to text, 39 in
`add_upper`, 22 in `divide`, 13 in `write_groups`; divide, 99.6 in `divide`.

```
Puck, add_upper and multiply_plainly   clang, strip<4>
mulx r13,rsi,rsi                       mulx r13,rbp,[rcx+0x10]
add  rsi,rdi                           adc  rbx,r14
setb r14b / movzx r14d,r14b            mulx r14,r15,[rcx]
..                                     adc  r11,0
bt   r14d,0                            add  r15,rax
adc  rsi,[rbp-0xe0]                    mulx rax,r12,[rcx+8]
setb al / movzx eax,al                 adc  r12,r8
mov  [rbp-0xc0],rax                    add  [rdi+r10-0x10],r15
```

`multiply_plainly` has 142 `setb` and `bt`, and 495 of its 1487 instructions touch the frame. `strip<4>` has none of the first and
10 of 130 in the frame. The steps in front of the back end have the carries of several rows in turns (`ask --steps`). By reading,
`Carries.find_woven` follows two sums at once and returns `false` at the third; the baseline listing has the same 143. What is missing:
bring the steps of one row together, so that each carry goes to the next instruction. Shape of the `match`: no.

`big_divide` is much closer because its inner loop has just two sums, and `adcx` and `adox` carry them. What is left: clang takes 8 words a
turn and Puck 4, clang subtracts into memory (`sbb [mem],r`) where Puck needs `not`, `adox`, `not` and a store, and
Puck reads the factor and a word from the frame each turn. That these make the 17 to 20 percent is not tested alone.

### `sort_u64_sorted` against landing 115: LIBRARY

47 percent of the program is in `Sorts.near`; most of the rest fills the keys outside the timed part. In 115 a pair was
`number(part[i]) < number(part[i - 1])`, with 8 pairs a turn by `vpcmpltuq`. Since "Sorts calls number once for each element" a turn
takes the key before from the last turn:

```
154, one key a turn                    115, eight a turn
mov rdi,[rdi+rcx*8]                    vmovdqu64 zmm0,[r9+rsi*8]
cmp rdi,r8 / adc rsi,0                 vmovdqu64 zmm1,[r9+rsi*8-8]
mov r8,rdi / jb                        vpcmpltuq k1,zmm0,zmm1 / vpblendmq / vpaddq
```

The change saves calls of `number`, which costs nothing here, since it only reads the key.
The back end could mend it too: a value that is only the element of the turn before can come from a shifted load. The row stays far ahead of C++ and C#.

### `map_miss` 32768: set apart

91 percent is in `Maps.place_of`. Against 115 the code differs by one check for an empty table. The loop does have the shape of the join:
`setb`, `sete`, `cmovne`, `cmove` and a value put into the frame and read back twice in one turn. The mend should move it, but how much of 2.4 is
the table and how much the loop is not shown. At 512 entries the row is 3.6 against 3.45.

## What `puckc` could not show

- `profile` measures only the baseline: `--isa upper` is refused without `--platform web`. So the code that was timed cannot be profiled.
- `loops` counts reasons and names no loop. Why `run_pop` and `falls_in` get no lanes had to be read from the source.
- `ask --code` has no share of time beside an instruction for a linked program.
- Nothing shows counts of the processor (cycles, microcode), nor what lies behind a view in memory.

Used in their place: `perf record` and `perf annotate` for the shares, `gdb` for the page test, `objdump`, a shell script to run the
rounds, and `grep` and `awk` to cut listings.

## Not done

- The C# rows were read in source only; no machine code of the JIT was looked at.
- The clock of C# was not measured.
- `big_*` have no test of one cause alone. Only the masked load of `list_sum` was proved by taking it away.
