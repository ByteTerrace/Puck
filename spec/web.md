# Web

A page of the web is a system like Windows and Linux: the [host](../src/host/README.md) and the
[node](../src/os/web/node.puck) run there as WebAssembly, with the files, threads, picture and input that the page gives
them. The files lie as those of the other systems do: what a program finds in [`src/host/web`](../src/host/web/os.puck),
the window, the sound and the datagrams in [`src/os/web`](../src/os/web/web.puck), and the card in
[`src/gpu/web`](../src/gpu/web/card.puck). Something else can take the place of the [page](../src/host/web/page.js) if it
does what this says.

## 1. What is served

[`puckc page`](../src/puckc/README.md#a-page-of-the-web) writes these files to one folder. All are fetched from the same
place, and nothing else is.

| File | Content |
|---|---|
| `index.html` `panel.css` `panel.js` `panel.wasm` `interface.js` | what is on the page: an [interface](interfaces.md) written in [Puck](../src/host/web/panel/panel.puck), and what keeps it alive |
| `page.js` `system.js` `card.js` | what the page does: the programs and their files, what a program finds (§5), and the picture (§6) |
| `editor.js` `editor.css` `editor.wasm` `element.js` | for an author: the [editor](../src/editor/README.md), a web component (§13). A page with `?play=` loads none of them. |
| `host.wasm` | the host for every game |
| `plays` | a line for each folder of worlds: its name, the name of its store and those of its worlds. No two folders of a page have one name, and no two worlds. |
| `play/<folder>` | the store of these worlds, a bundle. Its file `data` names the [data](lang.md#data) that they ask for. |
| `worlds` | the sources of the worlds, a bundle |
| `puckc.wasm` `sources` | for an author: the compiler, and a bundle with the sources that a world is built with (the library and [`ShaderMath`](../src/compiler/shader_math.puck)) and the compiled objects of the node, which no page builds |
| `version` | the digest of `puckc.wasm`, `host.wasm`, `worlds` and `sources`: with another one the page drops what it kept of the compiler's work (§11) |
| `tree` | only with `--compiler-sources`: a bundle with the sources of the compiler and of what stands around the world, which the command `page` needs to build the page again in the browser. Only that command fetches it. Its file `/web/tree-of` names the `version` that it belongs to, and with another one, or without the file, the command is refused. A page that `page` builds in such a page has it too. |

A bundle has for each file a line `<path> <bytes>` and then its bytes.

| Header | Why |
|---|---|
| `Cross-Origin-Opener-Policy: same-origin`<br>`Cross-Origin-Embedder-Policy: require-corp` | Without both a browser lets no threads share memory. The page then runs everything on one, with the same state. |
| `Content-Type: application/wasm` for modules | The compiler is compiled while it comes, and the browser keeps that code for the next visit. |
| `Cache-Control: no-cache` and an `ETag` | A file that is still the same is not sent again. |

The page opens the first world of `plays`. The worlds of one folder play together in one store, so the name of each opens
all of them, and **World** shows the source that declares the chosen one. For a name that no world has, the page says so
and which it has, and opens nothing. Its address can say more, and anybody can write a link. So what a link brings
is offered and not given: the page shows it and asks, unless the player took the same before. It never takes the place of
a save by itself. Once the player says no, the page goes on as if the link had not said it.

| Parameter | What it does | Asks |
|---|---|---|
| `world=<name>` | opens the world of this name, with its sources | no: the world goes on from its save |
| `play=<name>` | opens it alone | no, as above |
| `seed=<hex>` | begins the world again with that seed. **Begin again** takes the seed too. | if there is a save |
| `replay=<name>` | shows the [replay](input.md#10-replays) `<name>.replay` that lies beside the world. The browser keeps nothing of it, and `seed` and `network` say nothing then. | no |
| a data input, such as `words=-warp+1+3` | gives the world these words, as [data](#9-what-a-player-gives) | yes, with the words in the field |
| `network` | lets the world send and get [datagrams](#10-datagrams) | yes |
| `alone` | takes one thread, as a check: the state is the same | no |
| `low` | takes the form of the code for every browser (§4), as a check too | no |

## 2. Memory

A program has a memory of its own with addresses of 64 bits. Addresses are those of WebAssembly, so they mean the same
to all modules in it. From the lowest:

| Bytes | Content |
|---|---|
| 0–65535 | nothing. A browser does not stop a program that reads or writes through a null address, as a system does. |
| 65536–131071 | where the images are placed (§4), for helpers |
| up to a multiple of 65536 | the stack of the first thread, as long as the module says |
| what the module says | its constants and cells |
| the rest | what the program reserves, in [pieces](../src/system/web/spaces.puck) of 65536 bytes. The memory grows by it. |

Every reserved address takes memory. An [arena](../src/std/memory/arenas.puck) normally begins with 64 KiB. Its ranges
double up to 1 MiB. A larger block gets just the space for the block and the header, rounded up. A long list in a
[reserve](../src/std/memory/reserves.puck) can leave readable copies behind each time it moves. For that reason its
range grows to three times the last one, or more if the block needs it. When the space runs short the arena tries
what the block needs. A block needs one continuous piece.

To avoid replacing the buffer for every small request, the page can grow the memory by up to 1/64 of its size
or 8 MiB, whichever is smaller, in place of a shorter increase. If refused, it asks for just what it needs.
The browser can give less than the limit. The page reports the first refusal of an exact request, even if the
program can go on with less.

The node has [smaller pools](../src/os/web/node.puck). A host gets at most 256 MiB and a compiler at most 4 GiB.
The [self-build](../tests/pagevisits/builds.mjs) of the checkout must fit in 2,560 MiB, including the stacks, unused
space in ranges and gaps between them. The size at the end counts all of that since a WebAssembly memory never shrinks.
More worlds can take more space as the command keeps what it reads and builds for them.

Each form has two [stack limits](budget.md#who-is-admitted) of 512 KiB per thread. Calls across modules add the
linear frames together and the browser frames together. For the latter `puckc` models each call as
`160 + 8 * (parameters + results + locals + v128 locals)` bytes, using the locals the function declares.
If the browser runs out of stack, `system.js` stops the tick with a
[fault](abi.md#9-a-fault-in-the-code-of-a-world).

## 3. Threads

The threads of a program take turns on the thread of the page. One goes on until it waits. Then the page runs another
one whose wait is over, or draws. That takes JavaScript Promise Integration: `wait` and what else can last is a
`WebAssembly.Suspending`, and a thread begins by `WebAssembly.promising`. The back end puts `env.stack` back behind
every call of the page, for another thread may have moved it.

Only the [helpers](abi.md#8-a-loop-on-several-cores) of a tick are workers. They share the memory, never call the page,
and wait with `memory.atomic.wait32`. They have to be there before the program begins, as a browser starts none while
the page works. Nothing stops a helper: if a loop ends early, a range behind that step still goes on to its own end
before the tick does, and nobody uses what it did.

Plain loads and stores of two workers have no order, as the [language](lang.md#memory-and-processors) says for every processor. A word that says something to another worker is written and read by
the [atomic steps](pir.md#34-words-that-threads-share), or by `store_release` and `load_acquire`, which are
`atomic.store` and `atomic.load` here. Like the atomic steps they stop the page at an address that is no multiple of
the size.

## 4. Modules

A module is WebAssembly 3.0 as [`WebTarget`](../src/compiler/web/webtarget.puck) writes it, with memory64, table64, several results,
bulk memory, `v128` and atomic instructions. It takes no relaxed instruction, whose result can differ between machines.
[`WebRules`](../src/compiler/web/webrules.puck) is the one table of the instructions, held against the index of the
specification.
A [`switch`](pir.md#312-one-of-many-ways) is a `br_table` in the innermost of as many blocks as it has regions, each region
behind the end of its block. A call by the number of a function is that too, with a `call` in each region: functions in a
table of their own would be called through `call_indirect`, which compares the type at each call and lets no call be taken
into the caller.
A program exports `entry`, and an image `e0`, `e1` and so on in the order of its [exports](image.md).

| Import | What it is |
|---|---|
| `env.memory` `env.table` | what all modules of a program share |
| `env.stack` | mutable `i64`: the end of the stack in memory of the thread that runs |
| `env.base` `env.first` | `i64`: where the constants of this module lie, and its first place in the table |
| `env.fault` | takes the address of a message that ends in a NUL, and never returns |
| `env.split` | `(context i64, from i32, to i32, grain i32, body i64) -> i32`: runs the steps of a loop on several threads |
| `m.0` `m.1` … | what an image calls of others, in the order of its slots |
| `page.*` `gpu.*` | functions of the page, which only a program takes (§5, §6) |

The address of a function is its place in the table. Each thread has a table and globals of its own and places the
images there itself, by rows that all of them read ([`Map`](../src/host/web/host/map.puck)). There are 4,096 rows for
the images of all plans that are mapped at once, and a plan that finds none free is refused (`BUD04`). The program waits for
no helper before it gives an image back. So a helper copies what a row leads to, takes the copy only if the count of all
changes has not moved meanwhile, and leaves the constants out, which the program has written
([trials](../tests/imagetrials/imagetrials.mjs)). The first section of a module is a custom one with the name `puck`, all of it `u32`:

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

There are two forms of an image, the images of ISA 1 and ISA 2 in the [code table](plan.md#the-code-table) of the plan for
the processor `web`. The plan is the one that every other system has. The upper one is
for browsers with the wide arithmetic of 128 bits. `level` says 2 where `WebAssembly.validate` takes an `i64.add128`.
Both give the same bits, and an image that would be the same in both has one. `puckc link --platform web --isa upper` makes
a program of that form, which other browsers refuse.

`puckc` reads its own modules back ([`WebReader`](../src/compiler/web/webreader.puck)): it checks them as a browser does
and makes machine code of them. So `puckc check --platform web` runs every test as WebAssembly too, `puckc states` plays each
world in both forms, and `puckc run` one with `--platform web` or `--platform web --isa upper`, all without a browser. This says what is
right and never how long a page takes: that code works on the lanes of a `v128` in registers of 64 bits, where a
browser has an instruction. Ask the profiler of a browser for a time. What the
lines for one instruction of x86 say is held against V8 by
[`tries.mjs`](../src/host/web/tries.mjs), if somebody asks for it.

In a page the browser is the processor of `check`. It runs each test in the interpreter, and as a module of WebAssembly of
all tests, which [`Trapping`](../src/compiler/whole/trapping.puck) has placed. Each turn of a loop takes one from a count,
which each input of a test fills again,
so a call that would not end stops. What a test is handed by an address has ranges beside it in which a load or a store
of one value stops; a copy or a fill of many is not watched there. Calls that call themselves are not counted, two runs
with other secrets are not compared, and a test that needs more of the browser's own stack than there is counts as one
that was not run for its stack.

## 5. What a program calls

Numbers are `i32` and addresses, sizes and times `i64`. A path ends in a NUL. A time is in nanoseconds, and the greatest
number is one that never comes. `~` marks what may let other threads run.

| `page.` | Meaning |
|---|---|
| `say(kind, text, count)` | shows text: 1 a report, 2 an error |
| `now() -> i64`, `seconds() -> i64` | the clock of the page, and the seconds since 1970 |
| `chance(to, count)` | random bytes |
| `heap_of_system() -> i64`, `grow_to(end) -> i32` | where free memory begins, and whether it now reaches so far. [`Startup`](../src/system/web/startup.puck) gives it out for all of a program. |
| `argument_of(nth, to, room) -> i64`, `variable_of(name, to, room) -> i64` | writes a word of the command or a variable, and returns its bytes or −1 |
| `~wait(at, expected, time) -> i32`, `wake_up(at, count)` | as a futex: 0 woken, 1 another value, 2 the time is over. A wait can end at any time, so whoever waited looks at the word again. |
| `begin_thread(start, given, stack) -> i32`, `begin_helper(start, given, stack) -> i32` | runs the function at `start` with `given` and a stack that ends at `stack`, as §3 says |
| `thread_with(at) -> i64`, `count_cores() -> i32`, `level() -> i32` | the thread whose stack has that address, the cores, and the form of the code (§4) |
| `images_at(rows, count, last, split)`, `place_image(nth) -> i32`, `take_code()` | where the images stand and what runs their loops; places one or takes it away; places what other threads have placed |
| `place_trial(bytes, count, base, to, exports) -> i64`, `drop_trial(module)` | places a module of the tests that `puckc check` runs, and takes it away (§4) |
| `try_trial(target, context, end, came) -> i32` | calls `target(context)` of such a module with its stack in memory ending at `end`. 0 if it returned, with what it returned at `came`, else why not: a [cause](abi.md#9-a-fault-in-the-code-of-a-world) with its words behind that at `came`, or 6 for a call that needs more of the browser's stack than there is |
| `attempt(call, target, context, from, to, place, cause, text) -> i32`, `end_attempt(call)` | calls `target(context, from, to, place)`. A fault in it writes its [cause](abi.md#9-a-fault-in-the-code-of-a-world) and returns 0. The second leaves the call. |
| `~run_program_at(path, words, count, started) -> i64` | has the page play a store: what `puckc run` starts |
| `child_word(text, count)`, `child_start(path, count, folder, folder_count, streams) -> i64` | a word for the next program, and starts the module in the file at `path` with these words, over the same files and with a memory of its own. `streams` has 1 and 2 for output and errors that this program reads, and 4 and 8 for those that go where its own go. Gives the number of the program, or below 0 a number of Linux for why not: 95 where the page lets no program start others, as for a world. |
| `~child_wait(child, time) -> i64`, `child_end(child)`, `child_forget(child)` | its exit code with the signal above it (`code + (signal << 32)`), or −1 if the time is over; ends it; and gives back what is kept of it. It ends with the program that started it. |
| `~child_ready(child, time) -> i32`, `~child_read(child, to, room) -> i64` | 1 once it said something, 2 if it ended before that and 0 if the time is over; and the next bytes of what it said, or 0 at its end |
| `use_keys(names, count, requests)` | the keys that the program wants, by their names in a browser and their places, with a blank behind each. The others do what they always do. `requests` has 1 for a world with a seat for the keyboard, 2 for one that wants the mouse for itself, 4 for one that asks for motion and 8 while somebody writes. |
| `write_at(place, height)` | where somebody writes, in 1/65,535 of the picture: x in the lower half of `place` and y in the upper one |
| `rumble(gamepad, motors)` | the motors of a gamepad, a byte for each: the large and the small one, and those of its triggers |
| `hear_end(quit)`, `end_of(process, hard) -> i32` | where to say that the page ends, and ends what `run_program_at` began |
| `take_events(to, most, bell) -> i32` | writes what the player did since, at most so many (§7). What comes later wakes `bell`. |
| `send_datagrams(batch) -> i32`, `receive_datagrams(batch) -> i32` | sends the datagrams of a [`Datagrams.Batch`](../src/std/datagrams.puck) and returns 1 if they were handed on, and puts those that came into one and returns how many (§10) |
| `sound_open(is_mic, name, count, bell) -> i32`, `sound_close(is_mic)` | opens the microphone or the loudspeaker with this name, or the usual one. `bell` rings when one wants or has something. |
| `sound_level() -> i32`, `sound_play(from, count)` | how many frames wait to be played, and frames of two `f32` to play behind them, 48,000 in a second. While the browser plays nothing it is always full. |
| `sound_hear(to) -> i32`, `sound_name(is_mic, nth, to, room) -> i64` | the next 480 samples of the microphone, or 0, and the name of the nth device |
| `sound_give(from, count, rate, tick) -> i32`, `sound_collect(who, to, most, told) -> i32` | hands samples of a world to the page around this one, or returns 0 if that does not mix them; and takes those of the frame in this page |
| `file_open(path, how) -> i32` | 0 for one that is there, 1 for a new one, 2 to append, 3 to write over from the beginning, where what lies behind stays. 2 and 3 make a file that is not there. Returns its number, or 0. |
| `file_lock(path, shares) -> i32` | the same as 3, alone or shared with others until it is closed. The locks are those between the handles of one program. |
| `disk_kind`, `disk_open`, `disk_size`, `disk_read`, `disk_write`, `disk_close`, `disk_move`, `disk_remove`, `disk_make`, `disk_unmake`, `disk_list`, `disk_next`, `disk_look`, `disk_link`, `disk_read_link`, `disk_let_run`, `disk_renew` | the same files for [`src/system`](../src/system/web/disk.puck). Each gives an `i64`, which below 0 is a number of Linux for why it is refused. A path comes as an address and a count of bytes, and has to be UTF-8. `disk_look(path, count, follows, to)` writes six `u64`: the kind, the size, when the bytes and when anything was changed last, a number that a file keeps, and whether it can be run. No two changes have one time. Only these functions make links and follow them. |
| `~disk_store(path, count) -> i64`, `~disk_store_file(file) -> i64` | waits until the browser has kept all that changed before (§11), or says why not |
| `word_at(nth, to, room) -> i64`, `variable_at(name, count, to, room) -> i64` | a word of the command or a variable, as many bytes as it has, also if there is less room. The variable `PWD` is the folder that the program works in, else that is the root. |
| `file_size_of`, `file_read`, `file_write`, `file_seek`, `file_close`, `file_move`, `file_remove`, `folder_make`, `folder_is`, `folder_remove`, `stamp_of`, `entry_name` | what their names say. `entry_name(path, folders, nth, to, room)` lists a folder, from 0 until it returns −1. |

## 6. The picture

The node draws by [`Cards`](../src/gpu/cards.puck) on each system, and here [`WebCard`](../src/gpu/web/card.puck) is the
card. If `begin` gives 0, the node says that there is no WebGPU and stops (`NOD36`). The page gives 2 instead, says so
itself, and the worlds go on without a picture. The card takes the same [frame programs](frame.md) as Vulkan, with shaders in WGSL. It writes
each frame to memory, and [`card.js`](../src/host/web/card.js) hands it to
WebGPU. The bind group of a pass has the shown fields at 0 and the words of the kernels at 1. What the pass reads of the
frame ([24 bytes](frame.md#3-what-a-shader-reads)) are immediates, or the uniform buffer at binding 2 with 256 bytes for
each pass where a browser has none. The canvas shows sRGB. Depth is `depth32float` and greater is nearer.

| `gpu.` | Meaning |
|---|---|
| `begin() -> i32` | 1 with a card, 0 to stop without one, 2 to go on without a picture |
| `program(which, shown, work)` | begins the program 0 or 1 with buffers of so many bytes |
| `pipeline(which, vertex, count, fragment, count, how)` | its next pipeline. `how` has the blend (1 over, 2 add), 4 for a program with depth, 8 for a pass that tests it, and 16 for a kernel. |
| `~made(which) -> i32` | whether the card took all of them |
| `~next(to) -> i32` | waits for the display and writes `{ u64 now, u32 width, u32 height }`, or returns 0 once the card is lost |
| `draw(frame)` | draws a `Frame`, whose fields `card.puck` has |
| `release()` | ends the wait of `next`, for a frame thread that is to end while the page is hidden |

## 7. Input

The page says what happened, 40 bytes for each thing, and [`WebInput`](../src/os/web/webinput.puck) makes the
[events](input.md#7-devices-and-players) of a node of it:

```
0   u32 sort     1 a key, 2 a finger, pen or mouse, 3 a gamepad, 4 the page is hidden, 5 the mouse, 6 a character, 7 one that is not
                 decided, 8 a letter of the layout, 9 the size of the picture, 10 what the player has chosen for all pages
4   u32 way      0 it begins, 1 it moves, 2 it ends, 3 a wheel turns, 4 it is taken away, 5 the pointer is there,
                 6 it has left the picture
8   u32 id       the finger, gamepad or button of the mouse, the place of a key, where all ones stand for every key, a
                 character, or the bits of [`Viewports.Media`](../src/std/input/viewports.puck)
12  u32 age      how many microseconds ago it was: the page and the program have clocks of their own
16  i32 x, y     a place or a way in CSS pixels, as the size of the picture has them (what is drawn has these times
                 `devicePixelRatio`), or the left stick from -32767 to 32767, +y down
24  u32 more     the right stick, with y in the upper half, how hard something is touched, or with the size how many
                 pixels of the display are 96 CSS pixels
28  u32 buttons  those of a gamepad, by bits in the order of a browser, or 1 the mouse, 2 a finger, 3 a pen
32  u32 triggers how far they are pulled, the right one in the upper half
36  u32 device   the numbers of the maker and of the device, if the browser says them
```

The gamepads are the devices from 100 on. A browser gives those that it can map (`standard`), and each only once one of
its buttons was pressed. It tells neither how a gamepad is held nor of its touchpad, battery, lights or trigger effects, and
of two gamepads of one kind nobody knows which is which after a reload.

- A world without a seat for the keyboard takes the keys that [stand for a gamepad](input.md#what-a-tick-gets), and leaves the
  others to the browser.
- A hidden page tells `window` 3, and the node saves at once.
- While a world wants the mouse for itself, a click or a key has the browser lock the pointer. Escape ends that without a
  word to the page, which then tells of the key.
- While somebody writes, a field that nobody sees has the focus. So a phone shows its keyboard, and an input method shows
  its choices beside the caret of the world.
- What each key writes is told by Chrome and Edge alone.

## 8. Sound

`Sound` in [`system.js`](../src/host/web/system.js) has the loudspeaker and the microphone of a page, for a node and for the
[voice program](voice.md#8-in-a-page) alike, by one audio worklet at 48,000 samples in a second. A world keeps 80 ms ahead,
since all of a page takes turns in one thread. A browser plays nothing before the player has clicked or typed.

## 9. What a player gives

If a world asks for [data](lang.md#data) and has none, the page asks the player for a file or words for each name. A file
can also be dropped on it. The page puts them into the store ([format](release.md#4-the-install-record-and-the-launcher))
and keeps them like a save, so nothing of them leaves the browser. **Data** beside the sources asks again.

## 10. Datagrams

A browser gives a page neither UDP nor a port that others can reach. WebRTC would need a server for each meeting and a
protocol of its own on the other side. So a page that is opened with `?network` has a WebSocket to its server once the
player allows it, and that has a UDP socket for it: `/datagrams?port=<n>`, with `&near` for one that only this machine
reaches (`loopback`). The relay binds before accepting the WebSocket. A failed bind gives HTTP 503. The browser
hides that status, so the page reports an unavailable relay. The node polls a pending connection each tick and
retries a failed one after a second. Until the connection opens, outgoing datagrams are lost.

Each binary message is a [datagram](input.md#9-datagrams-between-machines) with four bytes of address and two
of port, highest first, followed by the payload. A successful send means the browser accepted the message.
The relay does not acknowledge UDP sends. The page queues up to 256 messages per connection, dropping further
arrivals until there is room. A new connection starts with an empty queue. The server releases its port when
it sees the disconnect.

The other side cannot tell such a player from one with a native node.
The server follows [RFC 6455](https://www.rfc-editor.org/rfc/rfc6455): it puts messages together that come in parts and
answers pings. It ends the connection with 1002 for a frame that breaks the rules, 1009 for a message longer than a
datagram may be, 1008 for one shorter than an address and 1003 for text. A datagram that is longer is dropped where
it arrives, here and in a native node.
[`DatagramServing`](../src/puckc/datagramserving.puck) does this for `puckc page --serve --network`, and only for pages of
its own that a browser on this machine shows.

## 11. What stays

The page keeps the files under `/out/run/<store>` in IndexedDB (database `puck`, store `files`, by path), but for
`running`, `log.txt` and `records.txt`. What changed in one turn goes in one transaction, so the browser has the files as they were
at one moment, and the [saves](release.md) hold as on a disk. The file `link` there has a line for what the player
took of a link for that world, with its name and its words. It keeps the edited sources under `/worlds`, the settings of
the editor in `/settings/editor` (§13), and what the compiler made under `/out/cache`, which goes with another `version`. A lock with the name `puck` lets one page keep files
at a time: a second one that is open plays, but keeps no saves and no edits, and says so.

A program that asks for a [stored](system.md#writing-a-file) file waits until a transaction with the durability `strict`
is complete, which has all that changed since the last such one. `Files.keeper` of
[`system.js`](../src/host/web/system.js) does that: a function that gets the paths with their bytes, or null for one that
is gone, and the path that somebody waits for, and resolves to 0 or to a number of Linux. Without one, as for a command of
`puckc` in its worker, the program hears that the page cannot promise it.

## 12. Browsers

| Needs | Chrome, Edge | Firefox | Safari |
|---|---|---|---|
| memory64 and table64 | 133 | 134 | 27.3 |
| JavaScript Promise Integration | 137 | 153 | 27 |
| WebGPU | 113 | 141 | 26 |
| threads, `v128` | 91 | 89 | 16.4 |
| wide arithmetic, if there | no | 155 | no |
| immediates in WebGPU, if there | 149 | no | no |

Tried are Chrome and Edge 159 and Firefox 157, all on Windows. Safari was not.

## 13. The editor

An author edits the sources in `<puck-editor>` ([`src/editor`](../src/editor/README.md)). `page.js` connects three parts
that do not know each other: the editor, the files of the page, and the language server. The server is the same
`puckc.wasm`, run as [`puckc language`](../src/puckc/README.md#editing) in a worker of its own. It starts when the text
first gets the focus, so a visitor who only looks does not wait for it.

The element sends these events. `detail` has `file`, an absolute path, and `text`.

| Event | Meaning |
|---|---|
| `starts` | The editor wants a language server. |
| `server` | `text` is for the input of the server. |
| `edited` | `file` has the content `text` now, 250 ms after the last key. |
| `saved` | The user saved `file`. An `edited` event comes first if the page does not have the text yet. |
| `wants` | The editor needs the content of `file`, for example to go to a definition or to rename in it. |
| `shows` | The editor shows `file` now, because the user went there. |
| `gathers` | The editor looks for something in all files. The page brings them with `texts`, and begins again if this comes once more. |
| `sets` | `text` has the settings, which the page stores. |

The page calls `editor.tell(name, …)`:

| Call | Meaning |
|---|---|
| `show` with file, text and whether it is read-only | shows the file |
| `file` with the same, or `missing` with a file | answers `wants`, or brings a new text of an open file, which the user can undo |
| `changed` with a file | the content of a file that is not open changed, so the server has to read it again |
| `renamed` with a file and its new name | An open text goes on under the new name, with its carets and the way back, and the server forgets the old one. |
| `gone` with a file | There is no such file any more. Where it was shown, the one before it shows, which `shows` says. |
| `files` with paths, one on each line | the files that the user can open by name |
| `texts` with paths, one on each line, their texts with a byte 0 between two, and whether they are read-only | some of the files that the editor `gathers` |
| `gathered` | There are no more of them. |
| `up` | The server runs and has received nothing yet. |
| `server` with bytes of its output | They may end anywhere, but not inside a character. |
| `down` with a reason, or "" | The server ended. The editor asks for it again after the next edit, at most five times in three minutes, and the user can start it at any time. |
| `go` with file, line and column from 1 | goes to the place of a message |
| `settings` with the stored text | gives the settings back |
| `picker` with `commands` or `files` | opens the command palette or the file list |
| `reading` with a bool | whether the user only reads: then the text takes no letters, a phone shows no keyboard, and the buttons that change it are gone |
| `focus` | moves the focus into the text |

**Settings** are lines of a name, a space and a value: `tries yes` or `tries no` states whether saving runs the tests of
the file, and `map yes` or `map no` whether a picture of the whole text shows beside it. `hover expanded` (the default)
or `hover compact` determines how each new hover card opens. `menu yes` (the default) has a right click and a long
press bring the editor's menu for the name there, and `menu no` leaves them to the browser. Each `program <path>` names a folder or file of the program
to check, as the arguments of `puckc check` do.

**What later versions keep.** These names and their meanings stay. New events, calls and settings can be added. The page
ignores an event that it does not know, and the editor ignores a setting that it does not know, so a setting never
changes its meaning: it gets a new name. Between the editor and the server there is only the Language Server Protocol
with the [additions](../src/puckc/README.md#editing) of `puckc`. The editor works without those additions, and another
editor can use the server.

**The server in a page.** A page has no standard input. `Input` of [`system.js`](../src/host/web/system.js) queues what
the page sends and ends the wait of the program that reads it. All threads of the server take turns in one worker (§3),
so a check yields to the thread that reads, and typing never waits for the server. The browser limits the depth of calls:
a source with more than about 100 nested blocks or parentheses can exceed it, which ends the server and not the editor.

## 14. A panel of one's own

`page.js` takes its view from `panel.js`, which exports `page`, an interface that hears and says what
[`Panel`](../src/host/web/panel/panel.puck) does. The [website](../src/site/README.md) has another one, and the page looks
at these other exports and page properties.

- **Source and game bundles.** A panel can export `loadBundle(path)` to return a promise of a
  `Uint8Array` for `code/<folder>` or `play/<folder>`. Each code bundle holds that folder's records
  from `worlds`. `code/files` lists every original path, one per line, so file search works before
  all folders are loaded. Worlds in a shared folder use the same bundle.
  Without it, and for a game exported with `data-alone`, the page fetches the original path directly.
- **A dialog for the data of a world.** With `has_data_sheet` set, the page asks for [what a player gives](#9-what-a-player-gives)
  in the view of the panel and not in a dialog of its own. The panel then hears `takes` with the name of the world and the
  words on the dialog, and `row` for each input: its name, whether there is something, how many bytes, its text, and a
  text from the link. It says `chooses` for a file, `given` and `gives`. [`SiteData`](../src/site/site_data.puck)
  has the rules.
- **A page that only plays.** If nothing in it has the id `editor`, the page plays one world and loads no editor, as with
  `play=`. With the attribute `data-alone` on `body` it also has no compiler: an author took the world out. Then `seed`
  says nothing, a page with another `version` begins the world anew, and the database and the lock of §11 are
  `puck <path>`, since such pages can stand side by side at one address.
- **A studio.** If `panel.js` exports the function `studio` too, the page calls it once the editor is there, with functions
  that change the sources, run the compiler and play a world ([`studio.js`](../src/site/studio.js) uses all of them). The
  panel then hears this too:

| Call | Meaning |
|---|---|
| `own` with names, one on each line | the worlds that somebody began in this browser. Each has its sources in `/worlds/<name>`, a file in `/settings/own` and its store under `/out/own/<name>/run`. If a later release has a sample of that name, the world gets another one. |
| `folders` with names | the folders of the samples, whose names no such world can have |
| `edited` with a word | whether the world has other sources than the page gave it |
| `kept` with `saving`, `saved` or `lost` | what became of the last edit |
| `builds`, `rested` | An edit went to the compiler, and nothing more comes of it. A worker says that once the compiler has slept 1.5 seconds since its last files, because it prints nothing for an edit that leaves the world as it was. |
| `built` with an exit code | the compiler ended |
| `began`, `fell` with an exit code | a world plays, or ended by a mistake |
| `loading` with a text | what stands in the place of the game until it shows, or "" once it does |

`Program.hold(is)` stops the clock of a program, and `step(ms)` moves it. The program still hears the page meanwhile, and its
worlds take an edit with the next step or once they go on.
