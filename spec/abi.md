# ABI

Windows and Linux share the [Puck ABI](../src/compiler/conventions.puck) for each instruction set. A page of the web has
another one for calls ([modules](web.md#4-modules)), and the same entry points, blocks and HostTable.

## 1. The Puck ABI

The host, node and modules use the same calling convention across both
instruction sets. The launcher and host start on baseline x86-64.
[Check CPU and OS support](../src/std/cpu.puck) before entering an image.
Report the first missing baseline feature and exit 1.

- ISA 1 requires x86-64-v3, `PCLMULQDQ`, `AES` and `ADX`, including `OSXSAVE` and
  `XGETBV(0)` bits 1 and 2.
- ISA 2 adds x86-64-v4, `IFMA`, `VBMI`, `VBMI2`, `GFNI`, `VPCLMULQDQ` and `VPOPCNTDQ`.
  The OS must also save opmask and `zmm` registers (bits 5–7).
- Vectors of 64 bytes and masks are how code for ISA 2 runs loops and copies, and no type that a source can name
  ([PIR](pir.md#310-byte-loops)). What a program does is the same on both.
- Guard [SHA instructions](pir.md#36-steps-not-every-processor-has) separately.
  Choose the highest usable image per entry of the [code table](plan.md#the-code-table). `--isa baseline` caps selection at ISA 1.

| Rule | Puck ABI |
|---|---|
| Integer and pointer arguments | `rdi rsi rdx rcx r8 r9` in order |
| `float32` arguments | `xmm0`–`xmm7` independently in order (non-`sim` only) |
| Wide integers | Pass and return 128 and 256 bits as two and four `u64` words respectively, low word first. |
| [Views](lang.md#11-views) | Pass and return an address followed by the length. Fixed-length views use only the address. |
| Optional results | A view length of 2^64 − 1 means `none`. Other results append a `bool` presence flag after the last integer word. |
| Further arguments | on the stack, 8 bytes each in argument order, the first at `[rsp + 8]` on entry. These slots and those of the results are the callee's to write until it returns. |
| Results | Integers and pointers use `rax rdx rcx rsi rdi r8 r9` in order. `float32` uses `xmm0`–`xmm7` independently. Further results take 8-byte caller-allocated slots above the stack arguments in result order. |
| Narrow integers | arguments and results narrower than 64 bits are sign- or zero-extended to 64 bits by their producer; `bool` is `0` or `1` |
| Callee-saved | `rbx rbp r12 r13 r14 r15`; every other general register, every vector register up to `zmm31` and every mask is caller-saved. Windows keeps only the low 16 bytes of `xmm6`–`xmm15`, so inbound thunks save no more. |
| Stack and red zone | `rsp` is 16-byte aligned at every `call` (`rsp ≡ 8 mod 16` on entry); Windows exception dispatch can overwrite bytes below `rsp`, so there is no red zone |
| Frame pointer | a frame begins `push rbp; mov rbp, rsp` and keeps `rbp` as its frame pointer. A part of a function that calls or keeps anything in memory of its own has one, and a function can have several such parts, of which no two have a frame at once. A part that does neither only pushes the registers that it saves, since no caller is found through it. The ways around the parts have no frame: `rsp` is what it was on entry |
| Stack probes | a frame of 4096 bytes or more touches every page between the old and new `rsp` in descending order, in steps of at most 4096 bytes, before storing below the new `rsp` |
| Context | passed explicitly as arguments; Puck code never uses thread-local storage or reads or writes `fs` or `gs` |
| MXCSR, DF, upper `ymm` | the control bits of `MXCSR` are those of `0x1F80` (nearest, masked exceptions, no FTZ or DAZ) and the direction flag is clear on every call and return. The six status flags of `MXCSR` are free; code writing upper `ymm` or `zmm` lanes clears them before calling or returning to foreign code (`vzeroupper` reaches registers 0 to 15, and no foreign code waits for the others) |
| Addressing | position-independent: code reaches its own text, const and binding slots `rip`-relative only (`spec/image.md` §3) |

A function passes large values otherwise if all its callers are in its own image or program and none calls it
through an address. That is every function but an export and an entry point, whichever source module it is written in,
and each version of a function that leaves a type open. A run of parameters from one struct with at least eight words
is the address of a block in the caller's frame. A function with at least eight result words writes them to a block
whose address is its first argument. The values lie there as the members of a struct do in memory. Nobody writes to a
block after its values are made: a function that changes such a struct changes values of its own, and the caller
makes no copy for it. No block address outlives the frame. Signature hashes never include these functions
([blocks](../src/compiler/blocks.puck)), and both sides of such a call are always of one image.

Views, references and tick state use implicit pointers. See
[memory contracts](lang.md#5-node-and-host-code) for source restrictions and
[mapping](image.md#5-the-two-phase-map-hostmap) for enforcement.

### Below the stack pointer

Code that reads below `rsp` gets the right value unless the system writes there just then, so its result shows nothing.
`puckc check --scribble` stands against it: it overwrites the memory below `rsp` behind each instruction of the machine
code, so a wrong read of any kind gives a wrong result. It does not see ways that no trial takes, what comes behind the
first 20,000 instructions of a call, and inputs of a block behind the first four.

Windows puts the state of the thread below `rsp` when it stops for an instruction, and writes only those parts of the
vector registers that are in use: the others keep what was there. Linux leaves out 128 bytes.
[What hears the step](../src/host/faults.puck) overwrites all of that which holds nothing.

### Secrets

A function that takes, gives or holds a [secret](secrets.md) is made of the same instructions as any other, of those
only whose time is the same for all operands. Before each `ret` it writes zeros over every buffer of its frame that
held a secret. Registers and the words of the frame where the compiler put a number aside are not cleared.
Two routines of the compiler are calls in such code: `wide reveal` gives back in `rax` what it gets in `rdi`, and marks
the place where a secret becomes public. `wide erase` writes zeros over the `rsi` bytes at `rdi`.
A secret goes to a function of another image only where the [interface](plan.md#1-products-and-their-keys) of its module
says that this takes one, and what it gives as a secret is one for its caller. The slot of such a call is bound by the
digest of that interface ([mapping](image.md#5-the-two-phase-map-hostmap)). No secret goes to the system or to a host.

### Entry points

| Export | Signature | Meaning |
|---|---|---|
| `tick` | `fn(ptr,ptr)->()` | `tick(self, env)`: `self` is the module instance’s arena block and `env` is its `TickEnv` |
| `begin` | `fn(ptr,ptr)->()` | same arguments as `tick` ([schedule](plan.md#5-one-tick-in-order)) |
| `migrate` | `fn(ptr,ptr,ptr)->u32` | `migrate(old, new, env)`: read-only old block, new block with defaults and derived copies and `MigrateEnv`; returns 0 to accept or 1 with a reason in `env` to refuse |
| `run` | `fn(ptr,ptr,ptr)->u32` | `run(host, entry_block, boot)` returns 0 to exit, 1 for `host.next`, 2 to restart selection, otherwise the exit code. Scheduler failures use 4 for the display, for a world that stopped in the window or for a replay that does not play, 5 for any other startup, and 6 where a replay as a text that nobody follows does not hold, for which the host ends with 1 ([reporting](release.md#what-the-player-is-told-and-the-log)). |
| `worker` | `fn(ptr,ptr,u64)->u32` | `worker(host, entry_block, arg)` returns 0 to end or 1 to park in the host (§6). |

```
TickEnv, 8-aligned (only 'tick' changes between ticks)
off       field
0         u64 tick                the tick being computed
8         ptr world               the 32-byte WorldId
16        u32 draw[3]             the instance's draw words d0, d1, d2 (spec/arithmetic.md §4)
28        u32 0
32        u32 inputs              n, the number of input pointers
36        u32 0
40        ptr input[n]            seats, records of ports and asks, and owners' blocks, in the order of their names (spec/plan.md §4)

MigrateEnv, 8-aligned
0         u64 tick                the switch tick
8         ptr world
16        ptr reason              256-byte buffer for a UTF-8 refusal message
24        u32 reason length       bytes written to reason
28        u32 0
```

[TickEnvs](../src/std/contracts/tickenvs.puck) holds `TickEnv` for the node, which fills it, and
for the compiler, whose code reads it.

The host’s [boot record](../src/std/contracts/boots.puck) stays read-only until `run` returns.
[Boots](../src/std/contracts/boots.puck) requires nonempty families and nonzero starting
and scheduled plan hashes. On decode failure the node logs `ABI06` and returns 5.

```
Boot, 8-aligned
off       field
0         u32 version = 8
4         u32 size                288 + 280 n + 40 s + 96 g, s the scheduled switches across all worlds
8         u32 reason              1 fresh, 2 restart, 3 switch ('run' returned 1; arena reused in place)
12        u32 run ordinal         export ordinal 'run' was entered by (spec/plan.md §3)
16        u64 sequence            accepted manifest sequence (spec/release.md §3)
24        D   manifest            accepted manifest hash
56        D   node plan           running node plan hash
88        u32 n                   world count
92        u32 g                   data that is given, at most 16
96        u32                     zero
100       u32 flags               bit 0 'record' (spec/input.md §2), bit 1 'follow': the worlds take the plans that host.edit names,
                                  bit 2 'network': the world in the window may send and get datagrams (spec/input.md §9),
                                  bit 3 'beside': the first four worlds that run by themselves are parts of the window (spec/input.md §7),
                                  bit 4 'apart': the worlds of a replay leave no entry in the index, and without bit 1 nothing at all (spec/release.md §4),
                                  bit 5 'paused': no world ticks before the console says so (spec/console.md §1),
                                  bit 6 'twice': verify replay, bit 7 'msaa': require four Vulkan samples per pixel, all other bits zero
104       u64 ticks               ticks since its start or resume that the first world takes, with no clock, before the node ends
                                  (which worlds count: spec/input.md §5); 0 until it is quit
112       u64 frames              frames the window draws, without a wait for the display, before the node ends; 0 until it is quit
120       D   replay              hash of the text whose players play all worlds (spec/input.md §10), or zero for live devices
152       u32 gamepads            which gamepads the window takes (spec/input.md §7): 0 those of the machine, 1 none,
                                  2 what the name stands for
156       u32 m                   bytes of the name, 1 to 127 if gamepads is 2, and else 0
160       bytes[128] name         of what stands for devices, UTF-8
288       n world entries, 280 bytes each, sorted by family then nonce, each once:
  0       D   plan                starting world plan hash
  32      D   replay              hash of the replay in bytes that this world plays alone (spec/input.md §2), or zero
  64      bytes[144] identity     what the WorldId is made of (spec/input.md §1)
  208     D   newer               checkpoint to resume after (spec/input.md §4), or zero for genesis
  240     D   older               fallback checkpoint that newer continued, or zero
  272     u32 k                   scheduled switch count for this world
  276     u32 first               the number of switches of the worlds before it
then each world's k switches in world order, 40 bytes each, ticks > 0 ascending and unique:
  0       u64 tick
  8       D   plan
then the data that is given (spec/release.md §4), 96 bytes each:
  0       bytes[64] name          zero-padded
  64      D   object              what it is
```

## 2. Foreign thunks

Thunks accept only §4 scalars (`ABI03`). For [`foreign c`](lang.md#foreign-calls),
images embed System V and Win64 outbound thunks and call through a platform slot with the target in `r11`. Mapping selects Win64 on Windows and x86-64 UEFI and System V
on Linux once per slot. Executables resolve `c` at link time, also for a function with a body under `foreign c`. An image has no such function: `check` refuses a world or a node that takes a module with one, and the linker refuses it in any image (`E008`).

- **Outbound Win64:** argument `i` (`0..3`, counting all arguments) passes in `rcx rdx r8 r9` (integer/pointer) or
  `xmm0`–`xmm3` (`float32`), and further arguments pass at `[rsp + 32 + 8(i - 4)]` above 32 bytes of shadow space with
  `rsp` 16-aligned at `call`.
- **Outbound System V.** Stack arguments start at `[rsp]` at the call, in order at eight-byte intervals.
  Registers match Puck. Variadic calls set `al` to the number of `xmm` argument registers used.
- **Inbound.** Save and restore the foreign `MXCSR` and, on Win64, `rdi`, `rsi` and `xmm6` through `xmm15`.
  Load Puck's `MXCSR`. For Win64 gates move `rcx rdx r8 r9 [rsp+40] [rsp+48]` to `rdi rsi rdx rcx r8 r9`.
- Extend narrow arguments on entry to Puck and narrow results on return from foreign calls. Foreign code
  need not supply the upper bits.

## 3. Calling into the image

A cross-module call is `call [rip + slot]` through the importer's sealed binding page (`spec/image.md` §5). Images reach
OS libraries only through the HostTable and `os`-module thunks over `host.sym` addresses.

## 4. Signatures and their hashes

Canonical text (`ABI02`) uses comma-separated `i8 i16 i32 i64 u8 u16 u32 u64 bool float32 ptr`
without spaces, as in `fn(ptr,u64)->u32` or `fn()->()`. Flatten vectors
in lane order and structs in member order. Results follow in order,
optional presence flag last. A `T?` that is
[one number](layout.md#2-sizes-and-alignment) is that number alone, with no flag: one register, with the same bits as in
memory, so its value or the pattern of `none`. Foreign signatures start with the convention
and one space. Variadic lists end in `...` (`sysv fn(ptr,...)->i32`).

For Puck alone, append ` = <arguments> ; <results> ; <preserved registers>`
using [§1 locations](#1-the-puck-abi) separated by single spaces,
`-` for an empty list. Hash the resulting text as
`SHA-256(tag("puck.sig.v2") ‖ ASCII text)`.
A mismatch [prevents linking](image.md#6-what-the-host-refuses) (`PKM23`).

## 5. The HostTable, v1

`run` and `worker` take the table first. All entries use the Puck ABI.

```
off        field
0          32   hash: SHA-256(tag("puck.host.v1") ‖ entries)
32         u32  version = 1
36         u32  platform: 1 Windows, 2 Linux, 3 a page of the web, 4 UEFI
40         u32  processor: 1 x86-64, 2 arm64, 3 web (spec/plan.md §3)
44         u32  page size = 4096
48         u32  capabilities: bit 0 'maps code'
52         u32  n = 34
56 + 8i    ptr  entry i
```

Hash the entries below as ASCII including
the final LF. [HostTables](../src/std/contracts/hosttables.puck) holds these fields, the
entries and their digest. The checker and
[host](../src/host/host.puck) take them from there. Before calling even `log`,
compare the digest to `host_interface_hash`, which is that of the compiler. Return 5 on mismatch (`ABI01`).

```
0 log fn(ptr,u64)->()
1 now_ns fn()->u64
2 sym fn(ptr,ptr)->ptr
3 object fn(ptr,ptr)->ptr
4 fetch fn(ptr)->u32
5 store fn(ptr,u64,ptr)->u32
6 release fn(ptr)->()
7 map fn(ptr,ptr)->u32
8 unmap fn(u64)->()
9 export fn(u64,u32,u32)->ptr
10 reserve fn(u32,u64)->ptr
11 seal fn()->()
12 commit fn(ptr,u64)->u32
13 decommit fn(ptr,u64)->()
14 thread fn(u32,u64,u64)->u32
15 wait fn(ptr,u32,u64)->u32
16 wake fn(ptr,u32)->()
17 quiescent fn()->()
18 gate fn(u32,u32,ptr,u64)->ptr
19 next fn(ptr)->()
20 stage_host fn(ptr)->u32
21 spawn fn(ptr,ptr,u64)->u32
22 install fn(ptr,u64)->u32
23 cpu fn()->u64
24 ready fn()->()
25 quit fn()->ptr
26 save fn(ptr,u32,ptr)->()
27 saved fn(ptr,ptr,ptr)->u32
28 edit fn(ptr,ptr)->u32
29 team fn(u32,u64)->u32
30 attempt fn(u64,ptr,ptr,ptr)->u32
31 each fn(u32,u64,ptr,ptr,ptr)->()
32 recall fn(ptr,u32,ptr)->u32
33 code fn(ptr,u64,ptr,ptr)->u32
34 console fn()->ptr
```

| Calls | Contract |
|---|---|
| `log`, `now_ns`, `sym` | Append one atomic UTF-8 line with LF. A line has at most 1024 bytes: a longer one can be cut in the log file and in the message at the end. Use monotonic nanoseconds outside simulation only. Resolve NUL-terminated ASCII library and symbol names or return null. |
| `object`, `saved`, `edit`, `release` | Release every successful read-only view. `object` returns verified bytes or null. `saved` reads only local saves and replays. `edit` reads the atomically replaced list of `<family> <plan digest>` lines, up to 64 KiB. |
| `fetch`, `saved`, `edit` | Return 0 for success, 1 for absence and 4 for store failure. `fetch` and `saved` return 2 for damage. `fetch` can contact the server and return 3 for network or response failure. Keep it off the frame thread. |
| `store` | Write durably to `saves/` by SHA-256 and return 0, or 1 on failure. |
| `map`, `export`, `unmap` | [Map](image.md#5-the-two-phase-map-hostmap) the code table with this digest and the plan that it names. Return 0 or the [failure code](image.md#6-what-the-host-refuses). Resolve block and ordinal to an address or null. Defer reclamation until §6 permits it. |
| `code` | Ask for a plan of a world family, or of the node without one, before anything of it is opened or fetched: whether the [release goes back to it](release.md#which-plans-a-machine-takes). Write the digest of its [code table](plan.md#the-code-table). Return 0, 5 if the release does not, or 1 to 4 as `fetch` does if that cannot be told. It can contact the server. |
| `reserve`, `seal` | Reserve once per sorted pool index below 64. Return null for `code`, unknown pools, excess size, failure or after sealing. |
| `commit`, `decommit` | Charge Windows commit or open Linux pages, which take memory only once they are touched. Return 0 on success or 1 on refusal. Decommit returns pages to the reservation. |
| `thread` | Start a worker by export ordinal with at least 64 KiB of stack. Return ID 1–64 or 0 on failure. |
| `wait`, `wake` | Wait on a `u32` with a nanosecond timeout. The greatest `u64` is no limit, and Windows rounds up to milliseconds. Return 0 on wake, 1 on mismatch or 2 on timeout. A 0 does not say that the word changed, so look at it again. Wake up to the requested count. |
| `quiescent`, `gate`, `next` | Declare retired references released, register a callback or supply the next node digest (§6). `gate` returns null for an index over 63 or an invalid class. |
| `stage_host`, `spawn`, `install` | Always fail with 1, 0 and 1 respectively. |
| `cpu` | Bit 0 reports SHA extensions and bit 1 AES instructions. Bits 32–39 hold the selected ISA. |
| `ready` | Signal [trial readiness](release.md#selection-and-trial) once. Promotion runs separately. |
| `quit` | Termination sets the `u32` at offset 0. The host increments and wakes the optional `u32*` bell at offset 8. |
| `save` | Submit [one instant](release.md#installed-worlds-and-replays) as 400-byte records. The host saves only records with `answer == 0` on entry. The `wanted` pointer is null for the final save. Otherwise 1 requests a save, 0 withdraws it and the host writes 2 before committing. |
| `recall` | Look up a 144-byte identity in the index, including sleeping worlds. Assign its save place and return two checkpoint digests, newer first. Return 0 if found, 1 if absent or 4 if unreadable. |
| `console` | The [desk](console.md#5-the-endpoint) of the console, or null while it is not open. It never goes away again. |
| `team`, `each` | Start helpers before sealing. Return the actual count, zero after sealing. Run `target(host, own, i)` of type `fn(ptr,ptr,u32)->()` for each index below `count` on the caller and helpers, which take them in that order. No call may depend on another. `rest` estimates the nanoseconds of all calls but the longest, and says how many helpers to wake. Join before returning (§8). |
| `attempt` | [Protect](#9-a-fault-in-the-code-of-a-world) `target(context)` of type `fn(ptr)->()` on up to 16 threads with sufficient stack. Calls cannot nest. Return 0 on success or the UTF-8 byte count in the 256-byte error buffer on a fault in the specified plan. |

Each [save record](../src/std/contracts/identities.puck) has this layout.

```
0          bytes[304] body       the checkpoint; the host fills in the last 32, the name of the snapshot
304        D from                the checkpoint that the run went on from, or zero for genesis
336        D name                the host writes the name of the checkpoint once it is in the store
368        ptr state             arena, or null to remove the world from the index
376        u64 length            arena bytes
384        u32 place             unique below 4096 and stable while resident
388        u8  loose             1 for a replay (store only, no index)
389        u8  asleep            1 to wait for a question before launch
392        u32 answer            0 requested, 1 kept, 2 refused (REL35, REL23),
                                 3 stale predecessor (REL34), 4 withdrawn
```

Read the bell before the quit word each turn to catch a simultaneous wake.
[Linux](../src/host/linux/os.puck) handles `SIGTERM`, `SIGINT` and `SIGHUP`.
[Windows](../src/host/win/os.puck) handles console interrupts, close,
logoff, shutdown, session end and `Local\puck-quit-<pid>`.
With `--owner <bond>` both also read a pipe that the program which started the
host holds open, and treat its end as one of these: the worlds are saved
even if that program was killed. A byte `c` in the pipe opens the [console](console.md#5-the-endpoint).

## 6. Gates and retirement epochs

For callbacks into replaceable code give the OS only addresses in the host, which stay. There are 64 gates compiled into
it. Class bits 0–3 give the integer or pointer argument count (0 to 6), bit 8 requests a result and all
others are zero. Each entry, including a nested callback, pins the generation before checking the target.
A closed or unregistered gate unpins and returns its closed value. Otherwise call the Puck target, unpin and
restore foreign state (§2).

The scheduler refuses node takeover (boot reason 3, `NOD09`). The host
supports it when `run` returns 1. It closes gates, drains callback pins
and waits for workers to leave the starting and running states. Returning 1
parks a worker in the host without a node return address. A worker in
`host.wait` still holds one, so the node must park or end workers before
returning 1.

The host maps the next plan, checks that its arena fits the first reservation
and reuses those bytes without migration. It resets gates for registration,
wakes parked workers at their old ordinals (missing exports end the thread),
unmaps the old node and enters `run` with reason 3.

On `unmap` ([image §7](image.md#7-retirement)), the host advances the retirement epoch. Each running
worker must have seen that epoch on return to the host, in `quiescent` or at `wait`. Parked, ended and waiting
workers hold no world code references and do not delay reclamation. The thread in `run`, which ticks the worlds, is no
worker and does not delay it either: the node calls `unmap` only once no tick can run that code.

## 7. The data-import cell

A callback without a user-data parameter reads its context from a PKM kind-2 data-import slot (`spec/image.md` §2),
filled by `host.map` with the address of a host-owned 64-byte, 64-aligned zeroed writable cell that lives until the
mapped binding is unmapped.

## 8. A loop on several cores

A PKM [kind-4 import](image.md#2-layout-of-the-file) binds `split` with
signature `fn(ptr,u32,u32,u32,ptr)->u32`. Pass context, start, exclusive end,
grain size and a range function `fn(ptr,u32,u32,u32)->u32`. Its arguments
are context, start, exclusive end and a unique concurrent place in `0..16`.
Both return the earliest exit or the exclusive end.

- Claim ranges in order with atomic add. Near the end of a loop a range may be
  shorter than the grain size, so that a slow core cannot hold it up for long.
  Small, nested or concurrent loops can run entirely on the caller. Join every
  started range before returning.
- The number of ranges says whether a loop is worth waking a helper for. A short
  one is shared with the helpers that look out, and only with them.
- Earlier exits take precedence over later faults. Discard speculative
  writes after the first exit. A later range can encounter an arbitrarily
  long loop on a path the serial program skips. After 50 µs, interrupt it
  by suspending the thread on Windows or sending `SIGUSR1` on Linux. In a page
  nothing interrupts it, and the loop waits until that range ends.
- Helpers retain no world code address between loops. They can sleep
  without delaying unmap. During `each`, helpers that finish their world
  calls can take ranges of another world’s loop.

## 9. A fault in the code of a world

`attempt` protects world calls. The host protects each [range](pir.md#39-steps-on-several-cores)
separately. After joining, propagate the earliest outstanding fault to
the enclosing protected call. Without one the process exits.

A Windows vectored handler or Linux signal handler (`SIGILL`, `SIGBUS`,
`SIGFPE`, `SIGSEGV`) records the fault and restores the saved stack and
instruction pointers. Stack overflow leaves no room for the handler.
So every form of a world is [checked](budget.md#who-is-admitted) before it gets a plan (`BUD07`), and a node looks at the stack that the
code table says.

World code holds no OS locks and makes no OS calls. Only memory writes
need [recovery](plan.md#a-tick-that-fails).
