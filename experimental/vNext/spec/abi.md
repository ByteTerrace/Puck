# ABI

The Puck ABI (choice 12), the foreign thunks the compiler generates in both directions, the HostTable the stub gives the
node, the stub-owned gate page for OS and driver callbacks (choice 11), safe points and `park`, and the data-import
cell. One ABI per instruction set, the same on every platform, is what lets one image serve Windows and Linux (choice 5)
and later UEFI and consoles of the same ISA: an image is per ISA, never per OS. The code is `bootstrap/Formats/Abi.cs`:
signature text and hashes, argument locations for each convention, and the HostTable. The conventions it follows are
the System V AMD64 psABI (§3.2) and Microsoft's x64 calling convention; the Puck ABI is our own only where neither
serves (no red zone, explicit context, the frame-pointer rule).

## 1. The Puck ABI

Every call between modules, and between the stub or node and a module, uses it. It is defined per instruction set;
v1 defines ISA 1, x86-64-v3 and PCLMULQDQ (so AVX2, BMI1, BMI2, FMA, LZCNT, MOVBE, SSE4.2; the SHA extensions only behind a CPUID check, in
hashing only). The selector and stub start on the x86-64 baseline. Before using any extension they check PCLMULQDQ and
the cumulative v2 and v3 requirements (`src/std/cpu.puck`). CPUID leaves are bounded by the basic and extended maxima.
Only after OSXSAVE and AVX are present does XGETBV read XCR0, whose bits 1 and 2 must both be set. A refusal names
the first missing feature and exits 1.

**Door:** AArch64 (ISA 2, with the Switch) gets its own Puck ABI section here, built on AAPCS64's
registers the way ISA 1 builds on System V's; the layout rules and PIR are already ISA-neutral, and
`spec/arithmetic.md`'s exact results are what keep state hashes equal across ISAs.

| Rule | Puck ABI |
|---|---|
| Integer and pointer arguments | `rdi rsi rdx rcx r8 r9`, in argument order among integer arguments |
| `f32` arguments (presentation code only) | `xmm0`–`xmm7`, in order among float arguments |
| `i128` and `u128` | two integer arguments or results each, the low word first. They pass between the functions of one module; a signature (§4) has neither |
| Further arguments | on the stack, 8 bytes each, in argument order: the first at `[rsp + 8]` on entry |
| Results | integer or pointer in `rax` (a second in `rdx`); `f32` in `xmm0` (a second in `xmm1`). A function called only inside its module may give more: each further one has the next 8-byte slot above the stack arguments, which its caller makes |
| Narrow integers | arguments and results narrower than 64 bits are sign- or zero-extended to 64 bits by whoever produces them; `bool` is 0 or 1 |
| Callee-saved | `rbx rbp r12 r13 r14 r15`; every other general register and every `xmm`/`ymm` register is caller-saved |
| Stack | `rsp` is 16-byte aligned at every `call` (so `rsp ≡ 8 mod 16` on entry) |
| Frame pointer | every function that calls or allocates a frame begins `push rbp; mov rbp, rsp` and keeps `rbp` as its frame pointer, so `perf` and our own walker follow `rbp` chains |
| Red zone | **none**: nothing below `rsp` survives (Windows writes below `rsp` on exception dispatch) |
| Stack probes | a frame larger than 4096 bytes touches every page between the old and new `rsp` in descending order, each touch at most 4096 bytes below the previous, before anything is stored below the new `rsp` |
| Context | passed explicitly as arguments. No thread-local storage; Puck code never reads or writes `fs` or `gs` |
| MXCSR | `0x1F80` (all exceptions masked, round to nearest, no FTZ or DAZ) on entry to Puck code; code that changes it restores it before it calls out or returns |
| Direction flag | clear on every call and return |
| Upper `ymm` | Code that writes upper lanes must clear them before calling foreign code or returning to it. The bootstrap emitter leaves them untouched |
| Addressing | position-independent: code reaches its own text, const and binding slots `rip`-relative only (`spec/image.md` §3) |

Simulation code passes only integers, fixed values and pointers, so the bytes a tick computes cannot depend on the
calling convention of the machine it runs on.

### Entry points

The exports the node and stub call have these signatures (the signature text of §4):

| Export | Signature | Meaning |
|---|---|---|
| tick | `fn(ptr,ptr)->()` | `tick(self, env)`: `self` is the instance's block in the arena; `env` is its `TickEnv` |
| migrate | `fn(ptr,ptr,ptr)->u32` | `migrate(old, new, env)`: the old block (read-only) and the new block (already holding the derived copy and defaults); `env` is a `MigrateEnv`. 0 accepts, 1 refuses with the reason written to `env` |
| run | `fn(ptr,ptr,ptr)->u32` | the node's `run(host, arena, boot)`: `arena` is the entry instance's block in the node plan's arena (`spec/plan.md` §2), as `self` is a tick's; `boot` is the boot record below. Returns 0 to exit, 1 to swap to the plan named by `host.next`, 2 to restart into the staged stub |
| worker | `fn(ptr,ptr,u64)->u32` | a core thread's body `worker(host, arena, arg)`, with `run`'s `arena`: returns 0 to end the thread, 1 to park (§6) |

```
TickEnv, 8-aligned, built by the scheduler once per instance and plan; only 'tick' changes between ticks
off       field
0         u64 tick                the tick being computed
8         ptr world               the WorldId, 32 bytes
16        u32 reads               r, the number of read pointers
20        u32 writes              w, the number of write pointers
24        ptr read[r]             the blocks this instance reads, in its interface's input order (spec/plan.md §3)
24 + 8r   ptr write[w]            the world-block regions it may write: its outbound event ports (spec/input.md §5)

MigrateEnv, 8-aligned
0         u64 tick                the switch tick
8         ptr world
16        ptr reason              256 bytes the migration writes a refusal's UTF-8 text into
24        u32 reason length       written with the text
28        u32 0
```

**The boot record** is what the stub tells the node. The stub writes it before each call of `run` and keeps it, read-only, until
that `run` returns; the node's arena stays the node's own state. Little-endian; the reader and writer are
`bootstrap/Formats/Boot.cs`.

```
Boot, 8-aligned
off       field
0         u32 version = 2
4         u32 size                the record's bytes: 96 + 232 n + 40 s, s the switches of every world
8         u32 reason              1 fresh: the first node of this install; 2 restart: the stub started again;
                                  3 switch: 'run' returned 1 and this is the plan 'host.next' named, with its arena migrated
                                  and the worlds pool as it was left
12        u32 run ordinal         the ordinal 'run' was entered by (spec/plan.md §2)
16        u64 sequence            the accepted manifest's (spec/release.md §3)
24        D   manifest            its name
56        D   node plan           the plan that runs: its pools and limits are in its budget section
88        u32 n                   the worlds to run
92        u32 flags               bit 0 'record': each world of devices that starts at its genesis keeps what its seats do, and the
                                  node stores it as a recording (spec/input.md §2) when it ends; all other bits zero
96        n world entries, 168 bytes each, sorted by family (bytewise) then identity, each world once:
  0       D   plan                the world plan a new world starts from: the manifest's for its family
  32      D   world               its WorldId (spec/input.md §1): the install record's, or the recording's
  64      D   recording           what its seats play (spec/input.md §2), or zero: its seats are devices
  96      u32 family length       1 to 64
  100     bytes[64] family        UTF-8, zero-padded
  164     u32 k                   the switches scheduled for this world
then each world's k switches, in the order of the worlds, 40 bytes each, ticks ascending and above 0, each once:
  0       u64 tick                the tick the world runs under the plan from
  8       D   plan                the plan, which the node offers at boot so that it prepares, acknowledges and switches at that
                                  tick through the usual path (spec/input.md §6)
then each world's checkpoints, in the order of the worlds, 64 bytes each:
  0       D   checkpoint          the checkpoint the world resumes after (spec/input.md §4), or zero: it starts at its plan's
                                  genesis. The install record's for a world of devices, --from's for a replay (spec/release.md §4)
  32      D   older               the one that checkpoint continued, which the world resumes after when the first is damaged, missing
                                  or refused, or zero: there is none
```
A node that cannot read it returns 0 from `run` after logging `ABI06`.

## 2. Foreign thunks

Code never calls an OS, a driver or the Vulkan loader directly. The compiler generates one thunk per declared foreign
signature, in each direction, from its declaration (`lang.md` §5; the fixed conventions only in programs and `os` modules,
`lang.md` §9), and from a **table of platform calling conventions**. Calls bind to the ABI (a calling convention), services
bind to the OS (`os` modules behind a `platform` interface), and a platform, an ISA and an environment, selects both:

| Convention | ISA | Platforms | Status |
|---|---|---|---|
| `win64` (Microsoft x64) | 1 | Windows; UEFI firmware calls; Xbox | v1 |
| `sysv` (System V AMD64 psABI) | 1 | Linux; PlayStation | v1 |
| `aapcs64` (Arm AAPCS64) | 2 | Switch, AArch64 Linux | a door: a row and its rules, when ISA 2 comes |

| Platform | Its C convention (`c`) |
|---|---|
| Linux, PlayStation, macOS | `sysv` |
| Windows, Xbox, UEFI firmware | `win64` |
| AArch64 platforms (the Switch, AArch64 Linux) | `aapcs64`, when ISA 2 comes |

This table is the one truth for each platform's C convention: `c` is the platform's C convention, from this table. A
platform has one C ABI, and anything hosted on it is built for that ABI (a hosted RADV under UEFI is compiled for
`win64`), so the binding stays platform → convention.

A foreign declaration names its convention (`win64 fn(...)`, §4), so one `os` module source can declare both and the
composer binds the image of the platform's. **`c`** is the platform's C convention for portable C APIs reached through
pointers (Vulkan's, through what `vkGetInstanceProcAddr` and `vkGetDeviceProcAddr` return): Rust's `extern "C"` is the
precedent. One image calls a `c` signature on either platform: its text holds both the signature's System V and Win64
outbound thunks, its call is `call [rip + slot]` with the target in `r11`, and the slot is a **platform import**
(`spec/image.md` §2, kind 3) that the map seals with the thunk for the stub's platform convention (a constant each stub
carries), so the image's bytes are the same on every platform and no call branches. A program (an executable, for one platform) resolves `c` to its platform's convention at link time.
A `c` function with a body (entered by foreign code) is refused in v1 (`E008`); callbacks are declared in the `os`
module with the platform's convention. In v1 a foreign signature holds only scalars (`i8`–`u64`, `bool`, `f32`)
and pointers; aggregates by value are refused at compile time.

**Outbound (Puck → foreign)**, given the arguments in Puck locations:

- **Win64:** argument `i` (counting all arguments, from 0) goes to `rcx rdx r8 r9` if it is an integer or pointer and
  `i < 4`, to `xmm{i}` if it is a float and `i < 4`, and otherwise to the stack at `[rsp + 32 + 8 (i - 4)]` at the
  `call`, above the 32 bytes of shadow space the thunk always allocates. The thunk keeps `rsp` 16-aligned at the `call`.
  Puck's callee-saved registers are a subset of Win64's, so nothing more is saved.
- **System V:** the registers are Puck's. Stack arguments are at `[rsp + 8k]` at the `call` in argument order. For a
  variadic callee the thunk sets `al` to the number of `xmm` registers used.
- **Both:** narrow arguments are extended as the Puck ABI requires; a narrow result is extended by the thunk after the
  call (neither foreign ABI guarantees the upper bits). MXCSR is `0x1F80` around the call. The upper-lane rule of §1 applies.

**Inbound (foreign → Puck)**: only through gates (§6), which save what Puck does not preserve: on Win64 `rdi`, `rsi` and
`xmm6`–`xmm15` (callee-saved there, caller-saved in Puck), and on both the foreign MXCSR (whose control bits are
callee-saved in both foreign ABIs). The gate moves Win64 arguments to Puck registers (`rcx rdx r8 r9 [rsp+40] [rsp+48]`
on entry to `rdi rsi rdx rcx r8 r9`) and extends narrow ones by the declared type.

The argument locations for every signature in `spec/vectors/abi/locate.txt` are the fixtures both directions are
checked against (`Abi.Locate`).

## 3. Calling into the image

A cross-module call is `call [rip + slot]`, one indirect call through the importer's sealed binding page
(`spec/image.md` §5). Images import nothing from the OS; the node reaches the OS only through the HostTable and the
thunks its `os` module generates over addresses from `host.sym`.

## 4. Signatures and their hashes

A signature's text is `fn(` its argument types joined by `,` `)->` and its result type, or `()` for none, with the types
`i8 i16 i32 i64 u8 u16 u32 u64 bool f32 ptr`, no spaces: `fn(ptr,u64)->u32`, `fn()->()`. A foreign signature prefixes its
convention: `win64 fn(ptr,u32,u64,i64)->i64`, `sysv fn(ptr)->i32`, and a variadic one ends its arguments with `,...`.

```
signature hash = SHA-256(tag("puck.sig.v1") ‖ the signature text, ASCII)
```

An image's export record and an import record carry the signature hash, and the stub binds a slot only when the two are
equal (`spec/image.md` §5).

## 5. The HostTable, v1

The stub gives the node one table, passed as the first argument of `run` and `worker`. Every function in it uses the
Puck ABI. Its layout:

```
off        field
0          32   hash: the HostTable's interface hash (below)
32         u32  version = 1
36         u32  platform: 1 Windows, 2 Linux (3 UEFI and the consoles are doors, unassigned in v1)
40         u32  isa: 1 (§1)
44         u32  page size = 4096
48         u32  capabilities: bit 0 'maps code', set when map can make bytes executable at run time
52         u32  n, the number of entries = 31
56 + 8i    ptr  entry i
```

Mapping code at run time is a capability, not a given: a retail console forbids it. Where bit 0 is clear, `map` serves
only plans whose images were linked ahead of time into the platform executable (`spec/image.md` §8), and refuses others
with `PKM25`.

| i | Entry | Signature | Contract |
|---|---|---|---|
| 0 | `log` | `fn(ptr,u64)->()` | one UTF-8 line (bytes, length) to the node's log, its newline added: whole beside every other thread's, whatever its length |
| 1 | `now_ns` | `fn()->u64` | monotonic nanoseconds; for scheduling and presentation only, never simulation |
| 2 | `sym` | `fn(ptr,ptr)->ptr` | library name, symbol name (NUL-terminated ASCII) → the address, or 0. `LoadLibraryA`/`GetProcAddress` or `dlopen`/`dlsym`; only `os` modules call it |
| 3 | `object` | `fn(ptr,ptr)->ptr` | digest (32 bytes), out length (`u64*`) → a read-only view of a verified object in the local store, or 0 if absent |
| 4 | `fetch` | `fn(ptr)->u32` | digest → makes the object present and verified: 0 present, 1 the store and the channel lack it, 2 its bytes did not hash to its name, the channel's (refused, never stored) or the store's when the channel has no others, 3 network failure, 4 the store refused: it has the object and cannot read it now, for another program holds the file, or it cannot keep what the channel gave (law `stub/fetch-answers`). Blocks: never on the frame thread |
| 5 | `store` | `fn(ptr,u64,ptr)->u32` | bytes, length, out digest → writes the bytes durably into the store under their SHA-256; 0 ok, 1 failed |
| 6 | `release` | `fn(ptr)->()` | ends a view `object` gave |
| 7 | `map` | `fn(ptr,ptr)->u32` | plan digest, out handle (`u64*`) → maps the plan's code in two phases (`spec/image.md` §5); 0 ok, else the number of the refusal (`PKM` code), 100 when the OS gives no pages, or 101 when the code pool has no room |
| 8 | `unmap` | `fn(u64)->()` | retires a mapped plan; the stub unmaps it once every thread has been quiescent since (§6) |
| 9 | `export` | `fn(u64,u32,u32)->ptr` | handle, instance index, export ordinal → the export's address in that instance's mapped binding, or 0 |
| 10 | `reserve` | `fn(u32,u64)->ptr` | pool number, bytes → a reservation, during node start only; 0 afterwards |
| 11 | `seal` | `fn()->()` | ends node start: `reserve` returns 0 from then on, so no allocation path remains (`spec/budget.md` §5) |
| 12 | `commit` | `fn(ptr,u64)->u32` | commits pages inside a reservation (address, bytes), at prepare: Windows commit charge, Linux touched pages; 0 ok, 1 refused |
| 13 | `decommit` | `fn(ptr,u64)->()` | returns committed pages to their reservation |
| 14 | `thread` | `fn(u32,u64,u64)->u32` | worker export ordinal of the node plan, argument, stack bytes (committed whole) → thread id, 0 on failure |
| 15 | `wait` | `fn(ptr,u32,u64)->u32` | address of a `u32`, expected value, timeout ns → 0 woken, 1 value differed, 2 timed out, at most about a millisecond after the timeout on a machine that is not busy, with the window minimized or not (`os-win/waits`). A waiting thread is quiescent |
| 16 | `wake` | `fn(ptr,u32)->()` | address, number of waiters to wake |
| 17 | `quiescent` | `fn()->()` | the calling thread holds no reference into retired code or arenas (a tick boundary) |
| 18 | `gate` | `fn(u32,u32,ptr,u64)->ptr` | gate index (0–63), class, target (a Puck function), closed value → the foreign-callable address to give the OS, or 0 |
| 19 | `handle_put` | `fn(u32,u64)->u32` | kind, native value → a stable id in the stub's handle table (window, device, socket); 0 when full |
| 20 | `handle_get` | `fn(u32)->u64` | id → native value, or 0 |
| 21 | `handle_drop` | `fn(u32)->()` | removes an id |
| 22 | `next` | `fn(ptr)->()` | names the node plan (digest) `run` swaps to when it returns 1 |
| 23 | `stage_stub` | `fn(ptr)->u32` | stub digest → writes the verified stub to `stubs/<hash>/` and makes it the install record's trial (`spec/release.md` §5); 0 ok. Open: the stub answers failure today (`src/stub/README.md`) |
| 24 | `spawn` | `fn(ptr,ptr,u64)->u32` | product digest, arguments (UTF-8, NUL-separated), length → a handle-table id for the worker process, 0 on failure. Open: the stub answers 0 today |
| 25 | `install` | `fn(ptr,u64)->u32` | manifest digest, sequence → persists the last verified head in the install record, atomically; 0 ok. Open: the stub answers failure today; it updates the record itself before launch |
| 26 | `cpu` | `fn()->u64` | CPU feature bits: bit 0 SHA extensions, bit 1 AVX-512F; what ISA 1 is made of (§1) is assumed |
| 27 | `ready` | `fn()->()` | the node is healthy: it calls this once, after it has started its worlds and each has completed a tick. A trial stub then promotes itself in the install record (`spec/release.md` §4) on a thread of its own, which tries again while another program holds the record (`REL23`, §4); this call touches no file, and otherwise does nothing |
| 28 | `quit` | `fn()->ptr` | the stub's quit cell: `u32` at 0 becomes 1 once the process is asked to end (SIGTERM, SIGINT or SIGHUP on Linux; on Windows a console's Ctrl+C, close, logoff or shutdown, or the named event `Local\puck-quit-<pid>` a launcher sets), and the node may put a `u32`'s address at 8, which the stub adds 1 to and wakes after it sets the word. The node reads the word after that `u32` at each turn of its tick thread, so no wait sleeps through it, and ends as after `stop`: `run` returns 0 once each world's checkpoint has been tried (`spec/input.md` §4); a store failure logs `NOD18`, while an install-record failure logs `REL23` (noted by the node without `NOD18`), leaving the previous line intact |
| 29 | `checkpoint` | `fn(ptr,ptr,ptr)->u32` | WorldId, the checkpoint this run resumed from (zero: genesis), the new checkpoint (32 bytes each; the new one and its snapshot already stored) → the install record's `checkpoint` line for that world, replaced atomically (`spec/release.md` §4); 0 ok, 1 no record or it could not be written, 2 the record has no world line with that WorldId, 3 the line has a checkpoint this run did not continue, and stays (`REL34`) |
| 30 | `save` | `fn(ptr,ptr,ptr,u64,ptr,ptr)->u32` | a checkpoint of a world as it plays (`spec/release.md` §4): the checkpoint's 175 bytes, whose last 32 the stub fills in; the checkpoint this run goes on from; the snapshot and its length; a `u32` of the node's, 1 while it wants this save and 2 from when the stub writes the record; where the checkpoint's name goes → stores both, replaces the world's line as `checkpoint` does, and removes what left it and may go. 0 ok, 1 not kept (`REL35` or `REL23`, said once until one is), 2 and 3 as `checkpoint` (nothing is stored), 5 no longer wanted |

The **interface hash** is `SHA-256(tag("puck.host.v1") ‖ T)`, where `T` is the table above as text: one line per entry,
`<i> <name> <signature>\n`, in index order (`0 log fn(ptr,u64)->()\n1 now_ns fn()->u64\n…`). The compiler derives
`host_interface_hash` (`lang.md` §5) from the table it uses for host calls. The node compares the header with
this constant before it touches any entry and refuses to start on a mismatch (`ABI01`). Changing the
table is the one update that is not hot: it needs a stub restart.

## 6. Gates, safe points and park

**Gates.** The stub owns one gate page, mapped RX at start and never unmapped, holding 64 gates. The OS and drivers are
only ever given gate addresses (a window procedure, a Vulkan debug messenger, a signal or console handler). A gate's
**class** is `u32`: bits 0–3 the number of integer or pointer arguments (0–6), bit 8 set when it returns a value; the
convention is the OS's (Win64 on Windows, System V on Linux). In v1 callbacks take integers and pointers only. A gate:

1. saves what the foreign ABI needs preserved (§2) and sets MXCSR to `0x1F80`;
2. **pins**: increments the pin count of the current node generation; if the gate is closed (a node swap is under
   way, or the gate has no target), it unpins and returns its closed value without calling anything;
3. calls its target with the arguments in Puck locations;
4. unpins, restores, and returns the target's result.

A node swap closes every gate, waits until the generation's pin count is zero (nested callbacks count once each), parks
every worker, migrates, and the new node re-registers its gates with `gate` before opening them. A callback that arrives
while a gate is closed gets the closed value (for example 0 from a window procedure that the OS then defaults).
The new node has the arena the first one declared, at its address and as it was left, so a plan that declares a larger one is refused before it
runs (law `stub/arena-bounds`).

**Safe points.** A core thread's body is a `worker` export the stub calls in its own loop. Returning 1 (park) is the
safe point: the thread is back in the stub, with no return address into the node's code. When every worker has parked,
`run` returns 1; the stub migrates the node arena (`spec/plan.md` §6), maps the new node, and calls each parked thread's
`worker` again by the same ordinal in the new node (or ends it if the new node lacks that ordinal). World arenas are in
the worlds pool and are not touched by a node swap. Native handles live in the stub's handle table across it.

**Retirement epochs.** A plan passed to `unmap` is unmapped once every stub-created thread has, since that call,
returned to the stub, called `quiescent`, or blocked in `wait`, and the node has already waited out the GPU's last use
(`spec/image.md` §7). An idle thread blocked in `wait` never holds up reclamation.

## 7. The data-import cell

A callback with no user-data argument (a console handler's `DWORD`, an X error handler) finds its context through a
**data-import cell**: an import of kind 2 (`spec/image.md` §2), whose slot the stub fills with the address of a 64-byte,
64-aligned, zeroed, writable cell it owns, one per mapped binding and import. The module stores its context there once
and reads it in the callback. The image itself stays read-only; the cell dies with the mapped binding.

## Refusals

| Code | Text |
|---|---|
| `ABI01` | `the HostTable's hash is {got} but this node was compiled against {want}; the stub and node disagree on the ABI, so restart into a stub of the same release` |
| `ABI02` | `signature '{text}' is not in the signature grammar (fn(types)->type, types i8..u64, bool, f32, ptr); write it as spec/abi.md §4 does` |
| `ABI03` | `{type} cannot cross a foreign boundary in v1; pass a pointer to it instead` |
| `ABI04` | `gate class 0x{class} has {n} arguments but gates take at most 6 integers or pointers; pack the arguments behind a pointer` |
| `ABI05` | `gate index {i} is outside 0..63; there are 64 gates` |
| `ABI06` | `the boot record's {field} is {value}, but {why}; the stub and node disagree on it, so restart into a stub of the same release` |

## Vectors

The [index](vectors/README.md#abi) lists them: `abi/` for locations, signatures and the HostTable, and [`boot/`](vectors/README.md#boot) for boot records.
