# Web

In a browser, the [launcher](../src/stub/README.md) and
[node](../src/os/web/node.puck) run as WebAssembly. The surrounding page
provides the services that native programs obtain from the operating
system. This reference defines the interface for any host that replaces
the [supplied page](../src/stub/web/page.js).

| Component | Responsibility |
|---|---|
| [Program host](../src/stub/web/system.js) and [stub](../src/stub/web/os.puck) | Files, module loading, memory, threads, waits and fault handling |
| [Platform adapter](../src/os/web/web.puck) | Window, player input, sound and datagrams |
| [Graphics adapter](../src/gpu/web/card.puck) | Submit a frame to WebGPU |
| [Page](../src/stub/web/page.js) | Load a world, present the editor, collect events and keep files between visits |

## 1. Serving a browser build

[`puckc page`](../src/puckc/README.md#a-page-of-the-web) writes the
following files to one directory. The page fetches all of its files
from that location.

| File | Content |
|---|---|
| `index.html`, `page.js`, `system.js`, `card.js` | User interface, [program services](#5-browser-host-functions) and [graphics](#6-the-picture) |
| `launcher.wasm` | Launcher shared by all games |
| `plays` | One line per world directory, with its name and the name of its store |
| `play/<folder>` | Bundle containing the store for this directory. Its `data` file names the requested [data inputs](lang.md#data). |
| `worlds` | Bundle of world sources |
| `puckc.wasm`, `sources` | Compiler and a bundle of library sources and precompiled node objects for the editor. The page does not compile the node. |
| `version` | the digest of all of it |

A **bundle** concatenates files. Each file starts with a line
`<path> <bytes>` ending in LF. The decimal byte count specifies exactly
how many file bytes follow. The next header begins immediately after
those bytes. A reader can therefore skip a binary file without searching
its contents for a delimiter.

| Header | Why |
|---|---|
| `Cross-Origin-Opener-Policy: same-origin`<br>`Cross-Origin-Embedder-Policy: require-corp` | Enable cross-origin isolation for shared memory. Without both headers the page runs on one thread and must produce the same simulation state. |
| `Content-Type: application/wasm` for modules | Allow the browser to compile `puckc.wasm` as it downloads and reuse the compiled code on the next visit. |
| `Cache-Control: no-cache` and an `ETag` | Revalidate a cached file before use. A matching tag lets the server respond without sending the file again. |

### Select a world and runtime options

The default is the first entry in `plays`. Use query parameters to
change the selection or run options. For example, `?world=<folder>&alone&low`
opens the editor and exercises the single-threaded, baseline path.

| Parameter | Effect |
|---|---|
| `world=<folder>` | Open the world and its sources. |
| `play=<folder>` | Open the world without the editor. |
| `seed=<hex>` | Start a fresh run with the supplied hexadecimal seed. |
| `alone` | Run on one thread. |
| `low` | Use the baseline WebAssembly image. |
| A declared data name | Supply text for that input. For example, `words=-warp+1+3` supplies `-warp 1 3`. |

## 2. Memory

Each program owns one linear memory, a contiguous array of bytes indexed
by 64-bit WebAssembly addresses. All modules of the program share that
memory, so an address identifies the same bytes in every module. A
WebAssembly page is 65,536 bytes. Its size differs from the native
[4 KiB page](image.md#3-mapped-layout).

| Address range, from low to high | Use |
|---|---|
| 0–65,535 | Unused. Address zero is a valid index into linear memory, so a null access need not trap. |
| 65,536–131,071 | Information helpers use to locate [loaded images](#4-modules) |
| Following pages | First thread's stack, sized by the module and rounded up to a page boundary |
| After the stack | Module constants and cells |
| Remaining space | Program allocations in [65,536-byte units](../src/std/memory/spaces.puck). Grow memory as needed. |

Reservations consume memory immediately. [Arenas](../src/std/memory/pages.puck)
therefore start small and double as they grow. The [web node](../src/os/web/node.puck)
also uses smaller pools. The launcher can use at most 256 MiB and the compiler
at most 4 GiB. The program reports an error if it needs more.

A world of the checkout plays in
160 MiB, of which 96 MiB are the pools, and the compiler takes 128 MiB to build it.

### Account for both stacks

A function uses a stack in linear memory and a separate stack managed by
the browser. For the first, `puckc` calculates the function's requirement
including its callees, as on x86. The code cannot inspect the browser's
stack. [Wasm](../src/compiler/wasm.puck) estimates 8 bytes per local and
160 per call, which is more than the engines take. Charge the larger
of the two requirements against the thread's [budget](budget.md).
If the browser's stack runs out sooner, the tick stops with a
[fault](abi.md#9-runtime-faults-in-world-code).

## 3. Threads

The program schedules ordinary threads cooperatively on the page's main
thread. A thread runs until it suspends. The page can then resume a
thread whose wait has ended or draw a frame.

JavaScript Promise Integration lets a WebAssembly call suspend while
JavaScript waits for a result. Wrap imports that can suspend, such as
`wait`, with `WebAssembly.Suspending`. Start a thread through
`WebAssembly.promising`. After each call into the page, the compiler's
back end restores `env.stack` because another thread may have changed
the shared stack pointer during suspension.

Only the [helpers](abi.md#8-parallel-loops) of a tick are workers. They share the memory, never call the page,
and wait with `memory.atomic.wait32`. They have to be there before the program begins, as a browser starts none while
the page works.

Ordinary loads and stores on different workers do not establish an
order between them. Use [atomic operations](pir.md#34-words-that-threads-share)
to publish and read a word that signals another worker.

## 4. Modules

[Wasm](../src/compiler/wasm.puck) emits WebAssembly 3.0 modules using
memory64, table64, multiple results, bulk memory, `v128` vectors and
atomic instructions. Relaxed instructions are excluded because they
can produce different results on different machines.
[WasmRules](../src/compiler/wasm_rules.puck) defines the instruction
table, checked against the specification index.

A program exports `entry`. An image exports `e0`, `e1` and so on, in
[export order](image.md#2-layout-of-the-file). The following imports
connect a module to the host and other images.

| Import | What it is |
|---|---|
| `env.memory`, `env.table` | Linear memory and function table shared by the modules executing on a thread |
| `env.stack` | Mutable `i64` stack pointer for the running thread |
| `env.base`, `env.first` | Two `i64` addresses, the base of the module's constants and its first function table index |
| `env.fault` | Takes the address of a NUL-terminated message and never returns |
| `env.split` | `(context i64, from i32, to i32, grain i32, body i64) -> i32`. Distributes loop iterations among threads. |
| `m.0`, `m.1`, … | Functions an image imports from other images, in binding-slot order |
| `page.*`, `gpu.*` | [Page](#5-browser-host-functions) and [graphics](#6-the-picture) functions imported only by a program |

A function address is an index into a table. Each thread has its own
table and globals and installs its own copies of the images. Shared
[image records](../src/stub/web/launcher/map.puck) let the threads
agree on the indices.

### The `puck` custom section

The first section is a custom section named `puck`. Offsets below
start at its payload after the name. Fields are little-endian `u32`
unless a different width is shown.

```
0     bytes of the constants and cells, which are placed at a multiple of 64
4     places that the module takes in the table
8     bytes of the stack in memory that its deepest export takes
12    number of exports
16    where in the file the flags of the memory stand: 5, which the page makes 7 where threads share it
20    n, the functions that can call themselves
24    for each: its number, how many calls can be open, with 1 << 31 where it counts
        them itself, and how many there are in all (u64)
```

### Select and test an image

The plan uses the two [ISA slots](abi.md#1-the-puck-abi) for baseline
and wide WebAssembly. The wide form uses 128-bit arithmetic instructions.
The host tests support by passing a module with `i64.add128` to
`WebAssembly.validate`. When validation succeeds, `level` can report 2.
Both forms must produce identical bits. If both would be identical
modules, the plan needs only one. A program linked with
`puckc link --platform web --upper` requires wide arithmetic.

[WasmReader](../src/compiler/wasm_reader.puck) reads the compiler's
modules back, checks them as a browser does and generates native code.
This supports the following checks without a browser.

| Command | Coverage |
|---|---|
| `puckc check --web` | Run every test as WebAssembly as well. |
| `puckc states` | Play each world using both WebAssembly forms. |
| `puckc run --end web` or `--end wide` | Play one world using the selected form. |

The separate [V8 comparison](../src/stub/web/tries.mjs) checks the
[WebAssembly helpers](../src/compiler/wasm_helps.puck) that implement
x86 instructions.

## 5. Browser host functions

Unless specified otherwise, numbers are `i32` and addresses, sizes and
times are `i64`. Paths end in NUL. Timeouts use nanoseconds. The greatest
unsigned value means no deadline. A leading `~` marks a call that may
suspend and let another thread run.

### Output, memory and environment

| `page.` | Meaning |
|---|---|
| `say(kind, text, count)` | Display `count` bytes of text. Kind 1 reports information and 2 reports an error. |
| `now() -> i64`, `seconds() -> i64` | Read the page's monotonic clock in nanoseconds or whole seconds since 1970, respectively. |
| `chance(to, count)` | Fill a buffer with random bytes. |
| `heap() -> i64`, `grow_to(end) -> i32` | Find the start of free memory or ensure memory extends to `end`. Growth returns 1 for success and 0 for failure. |
| `argument_of(nth, to, room) -> i64`, `variable_of(name, to, room) -> i64` | Copy an argument or variable value to the buffer. Return the byte count, or −1 if absent or too large. |

### Scheduling and execution

| `page.` | Meaning |
|---|---|
| `~wait(at, expected, time) -> i32`, `wake_up(at, count)` | Wait on the word at `at` while its value matches `expected`, or wake up to `count` waiters. Wait returns 0 on wake, 1 on mismatch and 2 on timeout. |
| `begin_thread(start, given, stack) -> i32`, `begin_helper(start, given, stack) -> i32` | Start the function at `start` with argument `given` and stack ending at `stack`. See [Threads](#3-threads). |
| `thread_with(at) -> i64`, `count_cores() -> i32`, `level() -> i32` | Identify a thread by its stack address, report available cores or select the image variant. |
| `images_at(rows, count, last, split)` | Register the image records, their count, the address of the latest change number and the function for parallel loops. |
| `place_image(nth) -> i32`, `take_code()` | Install or remove the image described by record `nth`, or apply changes published by other threads. |
| `place_trial(bytes, count, base, to, exports) -> i64`, `drop_trial(module)` | Load a module for `puckc check`, writing its export addresses at `to`, or unload it by handle. A zero handle indicates failure. |
| `attempt(call, target, context, from, to, place, cause, text) -> i32`, `end_attempt(call)` | Call `target(context, from, to, place)` under [fault protection](abi.md#9-runtime-faults-in-world-code). A fault records its cause and returns 0. `end_attempt` exits the protected call. |
| `~run_program_at(path, words, count, started) -> i64` | Start the requested launcher run for `puckc run` and return its exit code. |
| `hear_end(quit)`, `end_of(process, hard) -> i32` | Register where to signal termination or end the run started by `run_program_at`. |

### Devices and datagrams

| `page.` | Meaning |
|---|---|
| `use_keys(names, count, requests)` | Register requested keys as browser names and key numbers separated by spaces, with a final space. Request bits are 1 for a keyboard seat, 2 for exclusive mouse input, 4 for motion and 8 for text entry. Other keys retain normal browser behavior. |
| `write_at(place, height)` | Position the text caret in units of 1/65,535 of the picture. The low 16 bits of `place` hold x and the high 16 hold y. |
| `rumble(gamepad, motors)` | Set four one-byte motor strengths, from low byte to high byte, for the large motor, small motor and two triggers. |
| `take_events(to, most, bell) -> i32` | Write up to `most` queued [input records](#7-input) and return the count. New events wake `bell`. |
| `send_datagrams(batch)`, `receive_datagrams(batch) -> i32` | Send or receive a [Datagrams.Batch](../src/std/datagrams.puck) through the [relay](#10-datagrams). |
| `sound_room(rate) -> i32`, `sound(from, count, rate)` | Query how many stereo samples will fit, or queue that many pairs of `i16` samples. |

### Files and directories

File handles start at 1. All file operations refer to the program's
in-memory filesystem. [Persistence](#11-local-storage-and-saves) is a separate step.

| `page.` | Meaning |
|---|---|
| `file_open(path, how) -> i32` | Mode 0 opens an existing file, 1 creates a new file, 2 opens for append and 3 opens for overwrite. Return a handle or zero on failure. |
| `file_lock(path, shares) -> i32` | Open as in mode 3 and hold an exclusive or shared lock until close. Locks coordinate handles of one program. |
| `file_size_of(file) -> i64` | Return the file length in bytes. |
| `file_read(file, to, count) -> i64`, `file_write(file, from, count) -> i64` | Transfer bytes at the current position, advance the position and return the number transferred. A read at end of file returns zero. |
| `file_seek(file, at)`, `file_close(file)` | Set the absolute byte position or release the handle. |
| `file_move(from, to) -> i32`, `file_remove(path) -> i32` | Move or remove a file. Return 1 on success and 0 on failure. |
| `folder_make(path) -> i32`, `folder_is(path) -> i32` | Return 1 if a directory was created or exists, respectively. Otherwise return 0. |
| `entry_name(path, folders, nth, to, room) -> i64` | Enumerate immediate children from index zero. Select directories with `folders` or files otherwise. Return the byte count or −1 at the end or if the name does not fit. |

## 6. The picture

[WebCard](../src/gpu/web/card.puck) implements the node's
[Cards](../src/gpu/cards.puck) interface. Without WebGPU the node says so and stops (`NOD36`).

The [frame program](frame.md#4-the-frame-program) uses the same layout
as on Vulkan, with [WGSL](../src/compiler/wgsl.puck) shaders. WebCard
writes each frame to linear memory. [card.js](../src/stub/web/card.js)
reads the frame and submits it to WebGPU.

A pass's bind group uses binding 0 for snapshot fields and binding 1
for kernel results. Supply the [24 bytes of pass parameters](frame.md#3-what-a-shader-reads)
as immediate values when available. Otherwise use a uniform buffer at
binding 2 with a stride of 256 bytes per pass. The canvas displays sRGB.
Depth uses `depth32float`, with larger values nearer the viewer.

| `gpu.` | Meaning |
|---|---|
| `begin() -> i32` | 1 with a card, 0 without one, 2 where no picture is wanted |
| `program(which, shown, work)` | Begin preparing program slot 0 or 1. The two buffer sizes are in bytes. |
| `pipeline(which, vertex, count, fragment, count, how)` | Append a pipeline. The low two bits of `how` select blending (0 none, 1 over, 2 add). Flag 4 indicates a depth attachment, 8 enables the depth test and 16 marks a compute kernel. |
| `~made(which) -> i32` | Wait for all pipelines. Return 1 if they succeeded or 0 on failure. |
| `~next(to) -> i32` | Wait for the display and write `{ u64 now, u32 width, u32 height }`. Return 0 on device loss. |
| `draw(frame)` | Submit the frame described below. |
| `release()` | End the wait in `next` so the frame thread can exit while the page is hidden. |

The [frame descriptor](../src/gpu/web/card.puck) is 56 bytes. The
command array contains only the operations to execute for this frame.
It is distinct from the stored frame program.

| Byte offset | Frame field |
|---|---|
| 0, 4, 8, 12 | Four `u32` values for program slot, depth flag, command count and zero |
| 16, 24 | Snapshot address and byte count, both `u64` |
| 32 | `u64` address of the command array |
| 40 | Four `float32` clear color components |

Each 40-byte command starts with four `u32` values for pipeline index,
vertex or workgroup count, instance count and kernel flag. The remaining
24 bytes hold the pass parameters.

## 7. Input

The page writes one 40-byte record per event. [WebInput](../src/os/web/webinput.puck)
translates these into the node's [device events](input.md#7-devices-and-players).
Fields such as `id`, `x` and `y` have different meanings for different
event types.

```
0   u32 sort     1 a key, 2 a finger, pen or mouse, 3 a gamepad, 4 the page is hidden, 5 the mouse, 6 a character, 7 one that is not
                 decided, 8 a letter of the layout, 9 the size of the picture
4   u32 way      0 it begins, 1 it moves, 2 it ends, 3 a wheel turns, 4 it is taken away, 5 the pointer is there
8   u32 id       the finger, gamepad or button of the mouse, the place of a key, where all ones stand for every key, or a character
12  u32 age      how many microseconds ago it was: the page and the program have clocks of their own
16  i32 x, y     a place or a way in pixels of the picture, or the left stick from -32767 to 32767, +y down
24  u32 more     the right stick, with y in the upper half, or how hard something is touched
28  u32 buttons  those of a gamepad, by bits in the order of a browser, or 1 the mouse, 2 a finger, 3 a pen
32  u32 triggers how far they are pulled, the right one in the upper half
36  u32 device   the numbers of the maker and of the device, if the browser says them
```

Gamepad device numbers start at 100. A browser gives those that it can map (`standard`), and each only once one of
its buttons was pressed. The browser provides no orientation, touchpad,
battery, light or trigger-effect data. After a reload, two gamepads of
the same model can be indistinguishable.

- A world without a keyboard seat captures the
  [gamepad substitute keys](input.md#player-input-for-each-tick). Other keys
  retain normal browser behavior.
- When the page becomes hidden, it sends `window` event 3. The node
  saves immediately.
- For exclusive mouse input, a click or key press requests pointer
  lock. Escape releases the lock. The page reports Escape even if the
  browser consumes the key event.
- During text entry, the page focuses a hidden field at the world's
  caret. This lets a phone display its keyboard and an input method
  display composition choices near the insertion point.
- What each key writes is told by Chrome and Edge alone.

## 8. Sound

The page queues stereo buffers in order using Web Audio at the world's
sample rate. It aims to stay 80 ms ahead because browser scheduling
cannot guarantee a callback for every audio deadline. A browser plays
nothing before the player has clicked or typed.

## 9. Player-supplied data

If a world requests [data](lang.md#data) and has none, the page prompts
for a file or text for each name. You can also drop a file on the form.
The page adds these inputs to the
[world's store](release.md#4-the-install-record-and-the-selector)
and keeps them locally like a save. The page does not upload them.
Select **Data** beside the source editor to reopen the form.

## 10. Datagrams

The browser does not provide a UDP socket or a port that other machines
can reach directly. A page opened with `?network` uses a WebSocket to
its server. The server opens a UDP socket on the page's behalf. Other
nodes exchange [datagrams](input.md#9-datagrams-between-machines) with
that socket in the same format they use for native peers.

Connect to `/datagrams?port=<n>`. Append `&near` to restrict the UDP
socket to the local machine. Each binary WebSocket message contains an
IPv4 address (four bytes), a port (two bytes), then the payload. Encode
the address and port most significant byte first.

The server follows [RFC 6455](https://www.rfc-editor.org/rfc/rfc6455).
It reassembles fragmented messages and responds to pings. The following
conditions close the WebSocket.

| Close code | Condition |
|---|---|
| 1002 | Frame violates the protocol |
| 1003 | Text message |
| 1008 | Message shorter than the six-byte address and port |
| 1009 | Message exceeds the datagram size limit |

On the UDP side, both the server and native nodes drop oversized incoming
datagrams. [DatagramServing](../src/puckc/datagramserving.puck) provides
this relay for `puckc page --serve --network` only for its own pages
opened in a browser on the same machine.

## 11. Local storage and saves

The page uses IndexedDB database `puck`, object store `files`, with each
path as its key. It keeps files under `/out/run/<store>` except
`running` and `log.txt`. Changes from one turn go into one transaction,
so the browser has the files as they were at one moment, and the
[saves](release.md) hold as on a disk.

Edited sources live under `/worlds`. A new `version` invalidates compiler
output under `/out/c`. A lock named `puck` lets one page at a time keep
files. A second page can play, but saves neither its progress nor its
edits and reports this limitation.

## 12. Browsers

| Needs | Chrome, Edge | Firefox | Safari |
|---|---|---|---|
| memory64 and table64 | 133 | 134 | 27.3 |
| JavaScript Promise Integration | 137 | 153 | 27 |
| WebGPU | 113 | 141 | 26 |
| threads, `v128` | 91 | 89 | 16.4 |
| wide arithmetic, if there | no | 155 | no |
| immediates in WebGPU, if there | 149 | no | no |

The reported Windows tests covered Chrome and Edge 159 and Firefox
157. They did not cover Safari.
