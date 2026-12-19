# ABI

One Puck ABI per instruction set lets one compiled image serve Windows and Linux alike. `bootstrap/Formats/Abi.cs`
defines signature texts and hashes, argument locations for each calling convention, and the HostTable v1.

## 1. The Puck ABI

Every call between modules, and between the stub or node and a module, uses the Puck ABI. v1 defines ISA 1:
**x86-64-v3 and `PCLMULQDQ`** (AVX2, BMI1, BMI2, FMA, LZCNT, MOVBE, SSE4.2; SHA extensions only behind a CPUID check in
hashing). The selector and stub start on baseline x86-64, check basic and extended CPUID maxima, cumulative v2 and v3
features, `PCLMULQDQ`, `OSXSAVE` with `AVX`, and `XGETBV(0)` bits 1 and 2 (`src/std/cpu.puck`), and exit 1 naming the
first missing feature. Open: ISA 2 (AArch64 on AAPCS64 registers).

| Rule | Puck ABI |
|---|---|
| Integer and pointer arguments | `rdi rsi rdx rcx r8 r9`, in argument order among integer and pointer arguments |
| `f32` arguments | `xmm0`–`xmm7`, in order among float arguments (non-`sim` code only) |
| `i128` and `u128` | two integer arguments or results each, low word first; module-internal only (absent from §4 signatures) |
| Further arguments | on the stack, 8 bytes each in argument order, the first at `[rsp + 8]` on entry |
| Results | integer or pointer in `rax` (a second in `rdx`); `f32` in `xmm0` (a second in `xmm1`); further module-internal results take 8-byte caller-allocated slots above the stack arguments |
| Narrow integers | arguments and results narrower than 64 bits are sign- or zero-extended to 64 bits by their producer; `bool` is `0` or `1` |
| Callee-saved | `rbx rbp r12 r13 r14 r15`; every other general register and every `xmm`/`ymm` register is caller-saved |
| Stack and red zone | `rsp` is 16-byte aligned at every `call` (`rsp ≡ 8 mod 16` on entry); **no red zone** |
| Frame pointer | every function that calls or allocates a frame begins `push rbp; mov rbp, rsp` and keeps `rbp` as its frame pointer |
| Stack probes | a frame larger than 4096 bytes touches every page between the old and new `rsp` in descending order, in steps of at most 4096 bytes, before storing below the new `rsp` |
| Context | passed explicitly as arguments; Puck code never uses thread-local storage or reads or writes `fs` or `gs` |
| MXCSR, DF, upper `ymm` | `MXCSR` is `0x1F80` and the direction flag is clear on every call and return; code writing upper `ymm` lanes clears them before calling or returning to foreign code |
| Addressing | position-independent: code reaches its own text, const and binding slots `rip`-relative only (`spec/image.md` §3) |

### Entry points

| Export | Signature | Meaning |
|---|---|---|
| `tick` | `fn(ptr,ptr)->()` | `tick(self, env)`: `self` is the instance's arena block and `env` is its `TickEnv` |
| `migrate` | `fn(ptr,ptr,ptr)->u32` | `migrate(old, new, env)`: read-only old block, pre-copied new block and `MigrateEnv`; returns 0 to accept or 1 to refuse |
| `run` | `fn(ptr,ptr,ptr)->u32` | `run(host, arena, boot)`: returns 0 to exit, 1 to swap to `host.next`, or 2 to restart into a staged stub |
| `worker` | `fn(ptr,ptr,u64)->u32` | `worker(host, arena, arg)`: returns 0 to end the thread or 1 to return to the stub's loop |

```
TickEnv, 8-aligned (only 'tick' changes between ticks)
off       field
0         u64 tick                the tick being computed
8         ptr world               the 32-byte WorldId
16        u32 reads               r, the number of read pointers
20        u32 writes              w, the number of write pointers
24        ptr read[r]             blocks read, in interface input order (spec/plan.md §3)
24 + 8r   ptr write[w]            outbound event port states in the world block (spec/input.md §5)

MigrateEnv, 8-aligned
0         u64 tick                the switch tick
8         ptr world
16        ptr reason              256-byte buffer for a UTF-8 refusal message
24        u32 reason length       bytes written to reason
28        u32 0
```

**The boot record** (`bootstrap/Formats/Boot.cs`) is written by the stub and stays read-only until `run` returns; a node
that cannot decode it logs `ABI06` and returns 0:

```
Boot, 8-aligned
off       field
0         u32 version = 2
4         u32 size                96 + 232 n + 40 s, s the scheduled switches across all worlds
8         u32 reason              1 fresh, 2 restart, 3 switch ('run' returned 1; arena reused in place)
12        u32 run ordinal         export ordinal 'run' was entered by (spec/plan.md §2)
16        u64 sequence            accepted manifest sequence (spec/release.md §3)
24        D   manifest            accepted manifest hash
56        D   node plan           running node plan hash
88        u32 n                   world count
92        u32 flags               bit 0 'record' (spec/input.md §2); all other bits zero
96        n world entries, 168 bytes each, sorted by family (bytewise) then WorldId, each once:
  0       D   plan                starting world plan hash
  32      D   world               WorldId (spec/input.md §1)
  64      D   recording           recording hash (spec/input.md §2), or zero for live devices
  96      u32 family length       1 to 64
  100     bytes[64] family        UTF-8, zero-padded
  164     u32 k                   scheduled switch count for this world
then each world's k switches in world order, 40 bytes each, ticks > 0 ascending and unique:
  0       u64 tick
  8       D   plan
then each world's checkpoints in world order, 64 bytes each:
  0       D   checkpoint          checkpoint to resume after (spec/input.md §4), or zero for genesis
  32      D   older               fallback checkpoint that the first continued, or zero
```

## 2. Foreign thunks

The compiler generates one outbound or inbound thunk per declared foreign signature. v1 allows scalars (`i8`–`u64`,
`bool`, `f32`) and pointers only (`ABI03` on aggregates) and defines `win64` (Windows) and `sysv` (Linux); **`c`**
names the platform's C convention (`win64` on Windows, `sysv` on Linux). An image calling a `c` pointer embeds both
outbound thunks in its text and executes `call [rip + slot]` with the callee in `r11`, where `host.map` seals the
platform-import slot (`spec/image.md` §2, kind 3) to the host convention's thunk; an executable resolves `c` at link
time. Inbound `c` function bodies are refused (`E008`).

- **Outbound Win64:** argument `i` (`0..3`, counting all arguments) passes in `rcx rdx r8 r9` (integer/pointer) or
  `xmm0`–`xmm3` (`f32`), and further arguments pass at `[rsp + 32 + 8(i - 4)]` above 32 bytes of shadow space with
  `rsp` 16-aligned at `call`.
- **Outbound System V:** registers match the Puck ABI, stack arguments start at `[rsp + 8k]`, and variadic calls set
  `al` to the number of `xmm` registers used. Both conventions extend narrow arguments and results and keep `MXCSR` at
  `0x1F80`.
- **Inbound (via §6 gates):** gates save foreign callee-saved state (`rdi`, `rsi`, `xmm6`–`xmm15` on Win64, plus caller
  `MXCSR`), move Win64 arguments (`rcx rdx r8 r9 [rsp+40] [rsp+48]`) into `rdi rsi rdx rcx r8 r9`, and extend narrow
  values.

## 3. Calling into the image

A cross-module call is `call [rip + slot]` through the importer's sealed binding page (`spec/image.md` §5). Images reach
OS libraries only through the HostTable and `os`-module thunks over `host.sym` addresses.

## 4. Signatures and their hashes

A signature's text is `[win64 |sysv |c ]fn(<types>[,...])-><type|()>` over `i8 i16 i32 i64 u8 u16 u32 u64 bool f32 ptr`
with no spaces inside `fn(...)` (`ABI02`), hashed as `SHA-256(tag("puck.sig.v1") ‖ ASCII text)`.

## 5. The HostTable, v1

Passed as the first argument to `run` and `worker`, every entry using the Puck ABI:

```
off        field
0          32   hash: SHA-256(tag("puck.host.v1") ‖ "0 log fn(ptr,u64)->()\n1 now_ns fn()->u64\n...")
32         u32  version = 1
36         u32  platform: 1 Windows, 2 Linux
40         u32  isa = 1
44         u32  page size = 4096
48         u32  capabilities: bit 0 'maps code'
52         u32  n = 30
56 + 8i    ptr  entry i
```

The node checks `hash` against `host_interface_hash` before calling any entry (`ABI01`). Open: non-desktop platforms
and platforms where `maps code` is clear (`PKM25`).

| i | Entry | Signature | Contract |
|---|---|---|---|
| 0 | `log` | `fn(ptr,u64)->()` | writes one atomic UTF-8 line to the node log, appending LF |
| 1 | `now_ns` | `fn()->u64` | monotonic nanoseconds for scheduling and presentation, never simulation |
| 2 | `sym` | `fn(ptr,ptr)->ptr` | NUL-terminated ASCII library and symbol → address or 0 (`os` modules only) |
| 3 | `object` | `fn(ptr,ptr)->ptr` | digest, `u64*` out length → read-only view of verified store object, or 0 |
| 4 | `fetch` | `fn(ptr)->u32` | digest → 0 present and verified, 1 absent, 2 hash mismatch, 3 network error, 4 store error (blocks; never on the frame thread) |
| 5 | `store` | `fn(ptr,u64,ptr)->u32` | bytes, length, out digest → writes durably under SHA-256; 0 ok, 1 failed |
| 6 | `release` | `fn(ptr)->()` | releases a view returned by `object` |
| 7 | `map` | `fn(ptr,ptr)->u32` | plan digest, `u64*` out handle → maps plan code (`spec/image.md` §5); 0 ok, `PKM` code number, 100 OS page refusal, 101 code pool full |
| 8 | `unmap` | `fn(u64)->()` | retires a mapped plan for reclamation after a quiescent epoch (§6) |
| 9 | `export` | `fn(u64,u32,u32)->ptr` | handle, code-table index, export ordinal → function address or 0 |
| 10 | `reserve` | `fn(u32,u64)->ptr` | pool index, bytes → reservation during node startup; 0 after `seal` |
| 11 | `seal` | `fn()->()` | ends startup so `reserve` returns 0 thereafter (`spec/budget.md` §5) |
| 12 | `commit` | `fn(ptr,u64)->u32` | commits pages in a reservation (Windows commit charge, Linux touched pages); 0 ok, 1 refused |
| 13 | `decommit` | `fn(ptr,u64)->()` | returns committed pages to their reservation |
| 14 | `thread` | `fn(u32,u64,u64)->u32` | worker export ordinal, argument, committed stack bytes → thread id or 0 |
| 15 | `wait` | `fn(ptr,u32,u64)->u32` | `u32*`, expected, timeout ns → 0 woken, 1 value differed, 2 timed out (within ~1 ms on an uncontended host); quiescent while waiting |
| 16 | `wake` | `fn(ptr,u32)->()` | `u32*`, waiter count to wake |
| 17 | `quiescent` | `fn()->()` | marks the calling thread free of references into retired code or arenas |
| 18 | `gate` | `fn(u32,u32,ptr,u64)->ptr` | gate index `0..63` (`ABI05`), class (`ABI04`), Puck target, closed value → foreign callback address or 0 |
| 19 | `handle_put` | `fn(u32,u64)->u32` | kind, native handle → stable id in the stub's handle table, or 0 when full |
| 20 | `handle_get` | `fn(u32)->u64` | id → native handle, or 0 |
| 21 | `handle_drop` | `fn(u32)->()` | removes an id from the handle table |
| 22 | `next` | `fn(ptr)->()` | records the node plan digest to swap to when `run` returns 1 (Open: no node calls `next` today, `NOD09`) |
| 23 | `stage_stub` | `fn(ptr)->u32` | stages `stubs/<hash>/` as trial (`spec/release.md` §5); Open: `stub.puck` returns failure today |
| 24 | `spawn` | `fn(ptr,ptr,u64)->u32` | product digest, NUL-separated UTF-8 args, length → worker process handle id; Open: `stub.puck` returns 0 today |
| 25 | `install` | `fn(ptr,u64)->u32` | manifest digest, sequence → updates the install record; Open: `stub.puck` returns failure today and updates the record before `run` |
| 26 | `cpu` | `fn()->u64` | optional CPU feature bits: bit 0 SHA extensions, bit 1 AVX-512F |
| 27 | `ready` | `fn()->()` | called once after boot worlds complete a tick (skipping worlds whose saves are both missing or damaged by hash, or 5 s after the last verdict when every boot world has lost saves, `spec/release.md` §4); starts the stub's trial-promotion thread |
| 28 | `quit` | `fn()->ptr` | stub quit cell: `u32` at 0 becomes 1 on termination (`SIGTERM`/`SIGINT`/`SIGHUP` on Linux; console `Ctrl+C`/close/logoff/shutdown or `Local\puck-quit-<pid>` on Windows); optional `u32*` at 8 is incremented and woken |
| 29 | `checkpoint` | `fn(ptr,ptr,ptr)->u32` | WorldId, resumed-from checkpoint (zero = genesis), new checkpoint → atomically updates the install record's `checkpoint` line (`spec/release.md` §4): 0 ok, 1 write failed, 2 no matching world line, 3 non-continuing (`REL34`) |

## 6. Gates and retirement epochs

The stub maps one permanent RX page of 64 gates; OS and driver callbacks are given only gate addresses. Gate `class`
bits `0–3` encode the integer or pointer argument count (`0..6`, `ABI04`) and bit `8` indicates a return value. Each
gate saves foreign callee-saved registers (§2), sets `MXCSR` to `0x1F80`, increments the current node generation's pin
count (unpinning and returning its closed value if closed), calls its target in Puck locations, unpins and restores.

If `run` returns 1, `stub.puck` closes gates, waits for pins to reach zero, verifies that the next node plan's arena
fits the first plan's reservation (`stub/arena-bounds`), reuses that arena in place without running a migration, maps the
new plan and enters `run` with `reason = 3`. Open: node hot-swap worker parking and node arena migration.

A plan passed to `unmap` is reclaimed once every stub-created thread has since returned to the stub, called `quiescent`
or blocked in `wait`, after the node has waited out GPU use (`spec/image.md` §7).

## 7. The data-import cell

A callback without a user-data parameter reads its context from a PKM kind-2 data-import slot (`spec/image.md` §2),
filled by `host.map` with the address of a stub-owned 64-byte, 64-aligned zeroed writable cell that lives until the
mapped binding is unmapped.

## Refusals

| Code | Text |
|---|---|
| `ABI01` | `the HostTable's hash is {got} but this node was compiled against {want}; the stub and node disagree on the ABI, so restart into a stub of the same release` |
| `ABI02` | `signature '{text}' is not in the signature grammar (fn(types)->type, types i8..u64, bool, f32, ptr); write it as spec/abi.md §4 does` |
| `ABI04` | `gate class 0x{class} has {n} arguments but gates take at most 6 integers or pointers; pack the arguments behind a pointer` |

Other ABI refusal codes: `ABI03` (non-scalar foreign parameter or result), `ABI05` (gate index outside `0..63`), and
`ABI06` (invalid `Boot` record).

## Vectors

[`abi/`](vectors/README.md#abi) covers argument locations, signatures and the HostTable; [`boot/`](vectors/README.md#boot) covers boot records.
