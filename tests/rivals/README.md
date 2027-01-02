# Puck beside C++ and C#

The same work on what every runtime has: a program in [Puck](puck/rivals.puck), one in [C++](cpp/rivals.cpp) and one in
[C#](csharp/rivals.cs). Each prints a digest of every result, and the three have to agree.

## Rules

- Each side at what it ships: Puck's standard library; C++ with the standard library (`std::sort`, `std::stable_sort`
  where Puck's is stable, `std::vector`, `std::unordered_map`), `-O3 -march=znver4` for the Steam Machine; C# with the
  base class library (`SHA256.HashData`, `System.Numerics.BigInteger`, `Span.Sort`, `List<T>`, `Dictionary<,>`,
  `System.IO.Hashing.Crc32` if it needs no package beyond the SDK, else say so), Release, measured after warm-up, once as
  the default JIT and once as NativeAOT if that builds without anything new to install.
- Where a standard library has nothing (C++ has no SHA-256 and no big integers), write the plain textbook algorithm in
  C++ and say so in the table as "written here"; add NO outside library (no OpenSSL, no GMP) and install nothing.
- Where Puck's library does better than the textbook, C++ has the row twice: under the row's own name with the algorithm,
  the block sizes and the thresholds of Puck's library, in [like_puck.h](cpp/like_puck.h), so that compiler stands beside
  compiler, and with `_textbook` behind the name. A change to that algorithm in Puck's library is made there too.
- Where the sides differ by design, the README says so beside the row: which uses SHA instructions of the processor,
  which sort is stable, which map is open addressing, what a big integer's memory is.
- Every program prints, for each row, `<workload> <size> <nanoseconds for each operation> <digest of the result>`. The
  digest must be equal across the three for every row: a row whose digests differ compares nothing and is a failure.
  Inputs are made outside the timed part; the timed part repeats until at least 0.2 s, and the program reports the least
  and the median of at least 7 repeats.
- One process, and one thread that does the work. The README gives the command that pins it (`taskset -c <core>`), and says
  that the core, its clock and the versions of the three go beside every number, and that only what ran on the same core is
  compared. C# with the JIT gets a second core for the thread that compiles, and for nothing else.

Where a call of C#'s library is, or is believed to be, native code underneath, C# has a second row with the algorithm
written in C#, so that compiler stands beside compiler.

`System.IO.Hashing.Crc32` is in a package that is not part of the SDK, so CRC-32 is written here in C#.

The Deck (Zen 2) has no Clang, so there is no C++ on Zen 2.

## The rows

A line of output is `<workload> <size> <least> <median> <digest>`, with the two times in nanoseconds for one operation.

| Workload | Sizes | One operation | How the sides differ |
|---|---|---|---|
| `sha256` | 16KiB, 1MiB, 64MiB | a byte | What each ships. Puck's `Sha256.hash` uses the SHA instructions of the processor. `SHA256.HashData` is believed to call OpenSSL on Linux and CNG on Windows, and these to use the instructions. C++ is **written here** and does not use them. |
| `sha256_software` | the same | a byte | Without SHA instructions: Puck's `Sha256.hash_software`; C++ and C# **written here**. The C++ code is that of `sha256`. |
| `crc32` | the same | a byte | Puck's `Crcs.of` folds 64 bytes at a time by carry-less products. C++ is **written here** the same way, with the intrinsic for that product. C# has no such row. |
| `crc32_textbook` | the same | a byte | C++ and C# alone, **written here**: one table and a byte at a time. Its digests are those of `crc32`. |
| `find` | the same | a byte of the text | 8 letters of 16 at the very end of the text. `Texts.find` looks for the first and the middle byte at many places at once; `std::string_view::find` is believed to look for the first byte and compare there; `Span.IndexOf` is believed to use vectors. |
| `big_product` | 256, 4096, 8192 bits | one product | C++ is **written here** as Puck has it: six or four rows of products at a time, and Karatsuba from 32 words on. Puck and C++ write into memory of the caller, and a `BigInteger` is new for each result. Puck's `BigWords` takes no view of more than 256 words (16,384 bits), so there is no product above 8,192 bits and nothing of 65,536. |
| `big_divide` | 256, 4096, 16384 bits | one quotient with remainder | The divisor has half the bits. C++ is **written here** as Puck has it: Knuth's algorithm D, with each word of the quotient from a reciprocal and not from a division. Memory as above. |
| `big_to_text`, `big_from_text` | 256, 4096, 16384 bits | one conversion | C++ is **written here** as Puck has it: long numbers are split in halves, and digits come from products alone. C# makes and reads a `string` of UTF-16; the other two use bytes. |
| `big_product_textbook`, `big_divide_textbook`, `big_to_text_textbook`, `big_from_text_textbook` | as above | as above | C++ alone, **written here**: schoolbook, algorithm D with a division for each word, and 19 digits at a time, quadratic. The digests are those of the rows above. |
| `sort_u32_*`, `sort_u64_*` | 16KiB, 1MiB, 64MiB of keys | a key | `random`, `sorted`, and `equal` with 16 values. `Sorts.sort` is stable, sorts numbers by their digits, and takes a second buffer in each call and gives it back. `std::stable_sort` is stable and takes its own. `Span.Sort` is not stable and sorts in place. With keys that are only numbers no result shows the difference. |
| `list_append`, `list_sum`, `list_pop` | 16KiB, 1MiB, 64MiB of `u64` | an element | `Lists.List` that grows through `Growable.push` from a heap, `std::vector`, `List<ulong>`. `list_append` begins with an empty list. Puck and C++ give the one of the call before back in the timed part; C# leaves it to the collector, which runs in later calls. `list_pop` reads and removes the last element. |
| `list_first` | 8B | an element | `list_append` with a list of one value, so its only push has to get room first. A compiler that takes growing for rare in a loop pays for that guess here. The call of the row is in the number. The first room is for 8 elements in Puck, one in libstdc++ and 4 in C#. |
| `map_insert`, `map_find`, `map_miss` | 512, 32768, 2097152 entries | a key | `map_insert` begins with an empty map, as `list_append` does. `map_find` asks in another order than the keys went in. `Maps.Map` keeps its entries in a list, in order, beside an index with open addressing, and hashes with a number that each process draws. `std::unordered_map` chains a node for each entry, and `std::hash` of a number is believed to be the number. `Dictionary` is believed to chain within arrays. The keys are drawn at random. |
| `map_remove` | the same | one removal | Removes half of the keys. `Maps.swap_remove`, which moves the last entry into the gap: `Maps.remove` keeps the order, which the other two do not promise. |

`Span.Sort`, `BigInteger`, `List`, `Dictionary` and `IndexOf` are believed to be managed code. Memory and its collection
are the runtime's, which is native code, and large copies are believed to go to the C library's.

## How a row is timed

All three do the same. A row first runs for 0.2 s, and once at least, for nothing; C# runs 0.5 s, so that the tiered JIT
has replaced its first code. Then come 7 repeats of 0.2 s at least. A row whose operation changes its input (the sorts,
`list_pop`, `map_remove`) restores it outside the timed part and takes the clock around each call, whose cost is in the
number. The others take it around chunks of calls of about a millisecond. Every call goes through a pointer or a
delegate, but in C++ to a lambda that the compiler may inline. C# collects garbage before each row.

Inputs come from SplitMix64, written the same in the three. The state before the first draw is the number of the stream:
1 for SHA-256, 2 for CRC-32, 3 and 4 for the text and its pattern, 100 and 200 plus the number of words for the big
numbers, 300 and 400 plus the kind for the keys of 32 and 64 bits, 500 for the list, 600 to 604 for the maps. A digest
is FNV-1a over numbers of 64 bits.

## Build

Run all of this from the root of the checkout. Nothing here is a script.

On the Steam Machine (Zen 4), with Clang 22.1.2, libstdc++ 15 and the .NET SDK 11.0.101:

    ./bootstrap/seed/puckc link tests/rivals/puck/rivals.puck --platform linux --isa upper --out-file out/rivals/puck-zen4
    mkdir -p out/rivals
    clang++ -std=c++20 -O3 -march=znver4 tests/rivals/cpp/rivals.cpp -o out/rivals/rivals-cpp
    dotnet build tests/rivals/csharp -c Release --artifacts-path out/rivals/dotnet
    dotnet publish tests/rivals/csharp -c Release -r linux-x64 -p:PublishAot=true --artifacts-path out/rivals/aot

These flags and no others, for every row. `--isa upper` is what makes Puck's program one for Zen 4, as `-march=znver4`
does for C++. Publishing for Native AOT takes the instructions of the machine that publishes
(`IlcInstructionSet` in [the project](csharp/rivals.csproj)), so publish where the program runs. It restores the
compiler's package from NuGet, and on Linux needs a linker and the zlib headers. It is known to work on this machine.

On the Deck (Zen 2), with the .NET SDK 11.0.101:

    ./bootstrap/seed/puckc link tests/rivals/puck/rivals.puck --platform linux --out-file out/rivals/puck-zen2
    dotnet build tests/rivals/csharp -c Release --artifacts-path out/rivals/dotnet

Native AOT does not link on the Deck: it wants `clang` or `gcc`, and neither is there.

The project builds for the .NET of the SDK that builds it, 11 or 10.

On Windows, to compare digests and not for numbers:

    ./bootstrap/seed/puckc.exe link tests/rivals/puck/rivals.puck --platform windows --out-file out/rivals/rivals.exe
    clang++ -std=c++20 -O3 -march=native -D_ALLOW_COMPILER_AND_STL_VERSION_MISMATCH tests/rivals/cpp/rivals.cpp -o out/rivals/rivals_cpp.exe
    dotnet build tests/rivals/csharp -c Release --artifacts-path out/rivals/dotnet

The `-D` is for a Visual Studio whose library asks for a newer Clang than the one installed.

To check the Puck program without linking it, on Windows, in a shell that expands `*`, such as Git Bash:

    puckc check tests/rivals/puck src/system/*.puck src/system/win

## Run

Every program takes `--quick`, which runs each operation once, for the digests alone, and `--only <start of a name>`.
With `--clock` a row that takes the clock around each call has a second line, with `_clock` behind its name: the same
number of calls with nothing between the two readings, by the same measure. That much of the row is the clock's.
The rows of 64 MiB take several times that in memory.

Pin Puck, C++ and Native AOT to one fast core, and leave the other thread of that core and the machine idle. On the Steam
Machine `taskset -c 4` is a Zen 4 core and not a Zen 4c one; on the Deck all cores are alike, here core 2
([the machines](../../src/puckc/README.md#the-machines-that-measure)).

`dotnet build` leaves servers running. End them before any time is taken: `dotnet build-server shutdown`.

Steam Machine:

    taskset -c 4 out/rivals/puck-zen4 > out/rivals/puck.txt
    taskset -c 4 out/rivals/rivals-cpp > out/rivals/cpp.txt
    taskset -c 4 out/rivals/aot/publish/rivals/release_linux-x64/rivals > out/rivals/aot.txt

Deck:

    taskset -c 2 out/rivals/puck-zen2 > out/rivals/puck.txt

C# with the JIT compiles on a thread of its own while the row runs. On one core the two share it, and a row is then
timed in code that should have been replaced: on the Deck `map_miss` 512 took 23.6 ns on one core and 2.82 with a second
one, `big_product` 4096bit 55826 and 6424. So that program gets two cores, and once it runs, its first thread, which
does the rows, is pinned to the first of them. On the Deck, in bash:

    export DOTNET_TC_BackgroundWorkerTimeoutMs=927C0
    taskset -c 2,4 dotnet out/rivals/dotnet/bin/rivals/release/rivals.dll > out/rivals/csharp.txt &
    sleep 3; taskset -cp 2 $!
    grep Cpus_allowed_list /proc/$!/task/*/status

- The three seconds are needed. A thread gets the cores of the one that makes it, so if the first is pinned at once, the
  one that compiles is on its core too, and `map_miss` 512 is back at 23 ns.
- The variable is hexadecimal, ten minutes. Without it the runtime ends the idle thread that compiles and later makes a
  new one, on the core of the row. With it that thread is the same for the whole run.
- The last line has to show `2` for the first thread and `2,4` for the one whose `comm` is `.NET Tiered JIT`. Look again
  near the end of the run.
- While it runs, read each second how busy the two cores and their other threads are (`cpu2` to `cpu5` in `/proc/stat`)
  and the clock of both. The first core is busy all the time, the second for some hundredths, and the other threads idle.

On another machine take its fast core and one more whose other thread is idle too, on the Steam Machine 4 and a second one.

Then hold the digests together, on the Deck without the two files that are not there. This prints nothing if they agree,
and else each row with every digest that it has:

    awk '{sub(/_textbook$/, "", $1); print $1, $2, $5}' out/rivals/{puck,cpp,csharp,aot}.txt | sort -u | awk '{n[$1" "$2]++; d[$1" "$2] = d[$1" "$2]" "$3} END {for (r in n) if (n[r] > 1) print r d[r]}'

Each file has to have all of its rows, which this does not see: `wc -l` gives 63 for Puck and C#, and 78 for C++. On Windows the runs are the same commands without `taskset`.

Beside every number go the core, its clock while it ran
(`cat /sys/devices/system/cpu/cpu4/cpufreq/scaling_cur_freq`) and the versions: `git rev-parse --short HEAD`,
`clang++ --version`, `dotnet --version`, and the runtime and JIT or AOT that the C# program prints on standard error.
Only what ran on the same core is compared.

## Results

The columns of C# JIT below come from runs on one core, which the JIT shared with the row, and so do the numbers `Puck : C#`.
They do not hold until they are taken again as [above](#run).

Three whole runs of each program in turn, one process at a time. Each cell has the least and the median nanoseconds for
each operation, and how much the greatest of the three medians is above the least one, in percent. The least is that of
all runs, and the median that of the three medians. `Puck : best` is Puck's median by the least median of the others,
bold above 1.2.

On Zen 4 the column of landing 115 is three whole runs in turn with those of the programs by landing 114, on a later day than all
other columns of Zen 4. By landing 115 a loop of at most 64 bytes lies in one line of 64.

The program by landing 89 was not timed itself. It has the bytes of that by `puckc` dc8197ce90f8 of landing 80 (40b953c9f3) but
for one: the limit of a loop in `BigWords.is_clear`, which ends the program where it is reached. So its column is the run
of that program.

Two more columns have Puck by `puckc` bfaa3ada60d0 of landing 75, before loops ran in lanes, and by
`puckc` 19d31acd30ce of landing 70, whose `link` left out the passes over the code. The sources of the suite are those of
cecb1a389e for every program, and the library is that of the landing. C++ and C# ran in turn with that of landing 70. The others ran alone, within the hour and a half after.

On Zen 2 the column of landing 115 is the program by `puckc` 0b3fd223e673 (350ad83873). The program by `puckc`
5681cf95627a of landing 94 (ed921d6909) is, byte for byte, that of landing 89. These two and C# ran in turn. Two more columns are of the day before: Puck by `puckc` bfaa3ada60d0 of landing 75,
and by `puckc` 19d31acd30ce of landing 70, whose `link` left out the passes over the code. The sources of the suite and of the
library are those of cecb1a389e for every program. `Puck : C#` is the median of landing 115 by that of C#, bold above 1.2.

The programs by landings 75 and 94 run `list_pop` at one of two speeds, which can change from run to run. That by landing 115 has
one speed: its loop neither loads the count nor branches on it a second time.
A row can move by some percent with the address of its loop alone: `list_append` of 16KiB has the same code in every program of
landings 107 to 115 and takes 1.82 ns by landing 107, 2.02 to 2.22 by 113 and 1.71 by 115. Its loop has more than 64 bytes, and
no landing chooses a place for such a one.

| Machine | Core | Clock | Commit of Puck | Clang | .NET SDK and runtime |
|---|---|---|---|---|---|
| Steam Machine, Zen 4, SteamOS 3.9.10 build 20261217.1, Linux 7.2.15-valve-stable3.9-3 | thread 4, its other thread 10 idle | 4.84 GHz | 350ad83873 (landing 115), `puckc` 0b3fd223e673 | 22.1.2, libstdc++ 15 | 11.0.101, 11.0.1 |
| Deck, Zen 2, SteamOS 3.9.10 build 20261217.1, Linux 7.2.15-valve-stable3.9-3 | thread 2, its other thread 3 idle | 3.50 GHz | 350ad83873 (landing 115), `puckc` 0b3fd223e673 | not there | 11.0.101, 11.0.1 |

| Row | Size | Zen 4 Puck of landing 115 | Zen 4 Puck of landing 89, by the run of 80 | Zen 4 Puck of landing 75 | Zen 4 Puck of landing 70, without the passes | Zen 4 C++ | Zen 4 C# JIT | Zen 4 C# AOT | Zen 4 Puck : best | Zen 2 Puck of landing 115 | Zen 2 Puck of landing 94, the program of landing 89 | Zen 2 Puck of landing 75 | Zen 2 Puck of landing 70, without the passes | Zen 2 C# JIT | Zen 2 Puck : C# |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| `sha256` | 16KiB | 0.4289 / 0.4291, 0.0 | 0.4292 / 0.4296, 0.6 | 0.4294 / 0.4303, 0.5 | 0.4323 / 0.4337, 0.2 | 3.52 / 3.53, 0.2 | 0.4376 / 0.4390, 0.4 | 0.4366 / 0.4379, 0.3 | 0.98 | 0.8432 / 0.8926, 5.9 | 0.8434 / 0.8926, 0.1 | 0.8441 / 0.8945, 0.2 | 0.8465 / 0.8948, 2.5 | 0.6204 / 0.6215, 0.1 | **1.44** |
| `sha256` | 1MiB | 0.4264 / 0.4266, 0.0 | 0.4268 / 0.4272, 0.1 | 0.4269 / 0.4272, 1.5 | 0.4283 / 0.4299, 0.5 | 3.51 / 3.52, 0.1 | 0.4186 / 0.4212, 0.7 | 0.4195 / 0.4206, 0.1 | 1.01 | 0.8394 / 0.8400, 0.0 | 0.8396 / 0.8399, 0.0 | 0.8401 / 0.8411, 0.3 | 0.8402 / 0.8409, 0.1 | 0.5802 / 0.5804, 0.0 | **1.45** |
| `sha256` | 64MiB | 0.4279 / 0.4280, 0.0 | 0.4284 / 0.4287, 0.0 | 0.4283 / 0.4294, 1.8 | 0.4306 / 0.4324, 0.1 | 3.52 / 3.53, 0.4 | 0.4196 / 0.4244, 1.1 | 0.4214 / 0.4231, 0.0 | 1.01 | 0.8395 / 0.8402, 0.0 | 0.8397 / 0.8402, 0.0 | 0.8404 / 0.8410, 0.3 | 0.8402 / 0.8408, 0.1 | 0.5796 / 0.5806, 0.0 | **1.45** |
| `sha256_software` | 16KiB | 2.60 / 2.60, 0.0 | 2.59 / 2.60, 0.1 | 2.59 / 2.60, 0.5 | 9.49 / 9.53, 0.2 | 3.52 / 3.53, 0.2 | 3.19 / 3.21, 0.5 | 3.15 / 3.16, 0.3 | 0.82 | 3.72 / 3.72, 0.1 | 3.72 / 3.72, 0.1 | 3.73 / 3.73, 0.5 | 12.09 / 12.10, 0.1 | 4.85 / 4.87, 0.5 | 0.76 |
| `sha256_software` | 1MiB | 2.59 / 2.59, 0.1 | 2.58 / 2.59, 0.0 | 2.58 / 2.59, 0.3 | 9.44 / 9.49, 0.6 | 3.50 / 3.51, 0.3 | 3.19 / 3.20, 0.6 | 3.13 / 3.14, 0.1 | 0.83 | 3.71 / 3.71, 0.1 | 3.70 / 3.71, 0.2 | 3.71 / 3.72, 0.5 | 12.04 / 12.04, 0.0 | 4.82 / 4.85, 0.6 | 0.76 |
| `sha256_software` | 64MiB | 2.59 / 2.59, 0.0 | 2.59 / 2.59, 0.0 | 2.59 / 2.59, 0.6 | 9.44 / 9.50, 0.7 | 3.52 / 3.53, 0.3 | 3.19 / 3.21, 0.7 | 3.14 / 3.15, 0.1 | 0.82 | 3.71 / 3.71, 0.0 | 3.70 / 3.71, 0.1 | 3.71 / 3.72, 0.4 | 12.03 / 12.04, 0.0 | 4.84 / 4.85, 0.1 | 0.77 |
| `crc32` | 16KiB | 0.1044 / 0.1045, 0.0 | 0.1045 / 0.1046, 0.1 | 0.1045 / 0.1047, 0.5 | 0.1238 / 0.1244, 0.6 | 0.0521 / 0.0523, 0.2 |  |  | **2.00** | 0.1493 / 0.1494, 0.0 | 0.1492 / 0.1494, 0.1 | 0.1495 / 0.1496, 0.1 | 0.1588 / 0.1590, 0.0 |  |  |
| `crc32` | 1MiB | 0.1041 / 0.1041, 0.1 | 0.1041 / 0.1043, 0.1 | 0.1040 / 0.1042, 0.2 | 0.1233 / 0.1240, 0.7 | 0.0519 / 0.0523, 1.0 |  |  | **1.99** | 0.1484 / 0.1487, 0.2 | 0.1484 / 0.1487, 0.3 | 0.1489 / 0.1491, 0.3 | 0.1574 / 0.1579, 0.3 |  |  |
| `crc32` | 64MiB | 0.1060 / 0.1061, 0.0 | 0.1061 / 0.1063, 0.0 | 0.1061 / 0.1063, 0.7 | 0.1246 / 0.1258, 1.0 | 0.0524 / 0.0529, 1.1 |  |  | **2.01** | 0.1586 / 0.1588, 0.0 | 0.1587 / 0.1591, 0.1 | 0.1587 / 0.1591, 0.3 | 0.1687 / 0.1691, 0.2 |  |  |
| `find` | 16KiB | 0.0484 / 0.0484, 0.0 | 0.5278 / 0.5290, 0.2 | 0.5286 / 0.5297, 0.3 | 0.6456 / 0.6487, 0.5 | 0.2144 / 0.2153, 0.5 | 0.0327 / 0.0344, 6.5 | 0.0262 / 0.0291, 18.6 | **1.66** | 0.0752 / 0.0753, 0.1 | 1.13 / 1.13, 0.5 | 1.14 / 1.14, 0.3 | 1.10 / 1.11, 1.1 | 0.0663 / 0.0665, 3.3 | 1.13 |
| `find` | 1MiB | 0.0451 / 0.0452, 0.2 | 0.8022 / 0.8036, 0.1 | 0.7988 / 0.8014, 0.2 | 0.9417 / 0.9450, 0.4 | 0.2551 / 0.2659, 7.9 | 0.0218 / 0.0219, 0.5 | 0.0307 / 0.0325, 9.7 | **2.06** | 0.0959 / 0.0960, 1.6 | 1.32 / 1.32, 0.0 | 1.32 / 1.33, 0.6 | 1.24 / 1.25, 0.5 | 0.0603 / 0.0718, 18.6 | **1.34** |
| `find` | 64MiB | 0.0700 / 0.0700, 0.1 | 0.8198 / 0.8224, 0.6 | 0.8182 / 0.8190, 0.5 | 0.9548 / 0.9609, 0.8 | 0.3036 / 0.3067, 1.0 | 0.0626 / 0.0628, 2.4 | 0.0824 / 0.0872, 11.6 | 1.11 | 0.1160 / 0.1163, 0.2 | 1.32 / 1.32, 0.3 | 1.32 / 1.33, 0.6 | 1.25 / 1.25, 0.1 | 0.0935 / 0.1017, 8.8 | 1.14 |
| `big_product` | 256bit | 16.78 / 16.79, 1.0 | 17.44 / 17.48, 0.2 | 17.52 / 17.56, 0.2 | 35.85 / 36.02, 1.1 | 9.90 / 9.97, 0.8 | 263.8 / 266.1, 0.6 | 66.65 / 67.36, 0.7 | **1.68** | 28.21 / 28.24, 0.1 | 29.16 / 29.22, 0.1 | 29.41 / 29.44, 0.1 | 57.56 / 58.85, 4.4 | 525.7 / 527.5, 0.6 | 0.05 |
| `big_product` | 4096bit | 1816 / 1817, 0.2 | 2184 / 2189, 0.4 | 2181 / 2185, 0.1 | 3989 / 4004, 0.4 | 1206 / 1211, 0.7 | 31804 / 32017, 0.3 | 3837 / 3868, 0.5 | **1.50** | 3111 / 3115, 0.1 | 3583 / 3588, 0.2 | 3624 / 3631, 0.4 | 7199 / 7217, 0.2 | 55862 / 55933, 0.1 | 0.06 |
| `big_product` | 8192bit | 5560 / 5563, 0.1 | 6884 / 6895, 0.3 | 6881 / 6900, 0.4 | 12300 / 12348, 0.5 | 3721 / 3737, 0.7 | 46952 / 70771, 2.4 | 12150 / 12235, 0.4 | **1.49** | 9499 / 9513, 0.1 | 11146 / 11176, 0.2 | 11308 / 11327, 0.3 | 22072 / 22153, 0.3 | 20382 / 109612, 41.6 | 0.09 |
| `big_divide` | 256bit | 31.71 / 31.75, 0.8 | 36.84 / 36.90, 0.2 | 34.61 / 34.68, 0.2 | 52.25 / 52.80, 1.5 | 26.45 / 26.59, 0.5 | 95.30 / 288.8, 11.0 | 92.78 / 94.17, 1.4 | 1.19 | 63.53 / 63.66, 0.7 | 71.16 / 71.62, 0.6 | 69.80 / 69.98, 0.6 | 113.3 / 114.1, 0.4 | 215.5 / 401.9, 8.0 | 0.16 |
| `big_divide` | 4096bit | 1403 / 1409, 0.4 | 1419 / 1421, 0.5 | 1481 / 1486, 0.0 | 1889 / 1893, 0.5 | 719.8 / 723.1, 0.7 | 1880 / 1905, 0.9 | 1810 / 1827, 0.1 | **1.95** | 2067 / 2068, 0.1 | 2150 / 2151, 0.1 | 2173 / 2177, 0.6 | 2917 / 2920, 0.4 | 2847 / 2863, 1.2 | 0.72 |
| `big_divide` | 16384bit | 20085 / 20142, 0.2 | 19766 / 19777, 0.1 | 20338 / 20441, 0.2 | 25471 / 25678, 1.0 | 9204 / 9277, 1.4 | 23046 / 25360, 1.7 | 21553 / 21651, 0.6 | **2.17** | 28945 / 28970, 0.0 | 29329 / 29350, 0.0 | 29511 / 29547, 0.1 | 38963 / 39050, 0.5 | 36281 / 37630, 1.3 | 0.77 |
| `big_to_text` | 256bit | 85.67 / 85.80, 0.0 | 157.3 / 157.7, 0.2 | 165.0 / 165.5, 0.2 | 177.3 / 178.3, 0.8 | 65.17 / 65.67, 1.3 | 300.0 / 303.8, 3.7 | 153.9 / 155.1, 0.2 | **1.31** | 152.9 / 153.2, 0.3 | 281.9 / 282.5, 0.3 | 277.4 / 278.3, 0.3 | 321.1 / 321.9, 0.2 | 698.0 / 704.1, 2.3 | 0.22 |
| `big_to_text` | 4096bit | 3746 / 3749, 0.3 | 5046 / 5055, 0.7 | 5165 / 5176, 0.2 | 8181 / 8214, 0.4 | 2254 / 2262, 1.4 | 13482 / 14926, 2.2 | 13422 / 13506, 0.1 | **1.66** | 6019 / 6031, 0.1 | 8460 / 8472, 0.1 | 8489 / 8505, 0.2 | 13847 / 13908, 0.4 | 19847 / 24188, 2.9 | 0.25 |
| `big_to_text` | 16384bit | 50372 / 50414, 0.1 | 55919 / 55973, 0.1 | 58700 / 58769, 0.4 | 77309 / 77750, 0.7 | 26934 / 27183, 1.2 | 77478 / 81036, 4.4 | 75766 / 76434, 0.3 | **1.85** | 75134 / 75199, 0.0 | 87848 / 87925, 0.1 | 89676 / 89769, 0.2 | 122310 / 122535, 0.4 | 115012 / 123845, 8.7 | 0.61 |
| `big_from_text` | 256bit | 47.35 / 47.43, 0.2 | 47.98 / 48.08, 0.6 | 47.73 / 47.91, 0.3 | 67.78 / 68.39, 0.1 | 31.88 / 32.06, 0.6 | 647.1 / 1802, 93.5 | 284.4 / 287.2, 0.6 | **1.48** | 93.34 / 93.87, 0.5 | 86.24 / 86.42, 0.2 | 86.30 / 86.58, 0.3 | 111.2 / 111.6, 0.9 | 1433 / 3788, 3.1 | 0.02 |
| `big_from_text` | 4096bit | 1742 / 1743, 0.0 | 1885 / 1888, 0.1 | 1899 / 1904, 0.2 | 3306 / 3326, 0.7 | 1099 / 1104, 0.7 | 31285 / 45033, 43.2 | 7333 / 7387, 0.9 | **1.58** | 2896 / 2900, 0.1 | 3174 / 3191, 0.0 | 3109 / 3118, 0.3 | 5702 / 5721, 0.4 | 92105 / 93453, 1.3 | 0.03 |
| `big_from_text` | 16384bit | 20240 / 20253, 0.6 | 22051 / 22064, 0.0 | 22233 / 22323, 0.5 | 42754 / 42943, 0.4 | 12113 / 12156, 0.4 | 43541 / 43684, 3.4 | 42020 / 42447, 0.8 | **1.67** | 32370 / 32393, 0.1 | 35248 / 35279, 0.1 | 35271 / 35324, 0.3 | 72356 / 72516, 1.0 | 67899 / 68610, 1.5 | 0.47 |
| `sort_u32_random` | 16KiB | 3.91 / 3.91, 0.3 | 3.92 / 3.94, 0.7 | 4.13 / 4.19, 14.6 | 16.22 / 16.31, 0.6 | 15.91 / 15.99, 0.5 | 7.28 / 7.59, 3.4 | 18.73 / 18.87, 0.1 | 0.52 | 6.46 / 6.52, 0.9 | 6.98 / 7.00, 0.2 | 6.86 / 6.89, 0.6 | 25.42 / 25.45, 0.2 | 39.67 / 39.98, 1.6 | 0.16 |
| `sort_u32_random` | 1MiB | 5.39 / 5.40, 0.1 | 5.39 / 5.41, 0.1 | 5.93 / 5.97, 0.4 | 22.24 / 22.32, 0.6 | 30.56 / 30.74, 0.8 | 40.20 / 42.34, 2.9 | 61.73 / 62.23, 0.4 | 0.18 | 8.75 / 8.79, 0.3 | 9.22 / 9.27, 0.5 | 9.38 / 9.43, 0.7 | 34.03 / 34.06, 0.2 | 61.95 / 63.94, 2.4 | 0.14 |
| `sort_u32_random` | 64MiB | 11.94 / 12.77, 3.6 | 11.80 / 12.67, 3.6 | 12.02 / 12.86, 3.8 | 38.17 / 38.62, 1.5 | 44.94 / 45.05, 0.3 | 54.72 / 55.97, 2.4 | 82.64 / 82.86, 0.1 | 0.28 | 16.04 / 16.09, 0.2 | 16.13 / 16.18, 0.1 | 16.20 / 16.24, 0.1 | 57.34 / 57.41, 0.1 | 84.27 / 86.23, 2.7 | 0.19 |
| `sort_u32_sorted` | 16KiB | 0.5541 / 0.5542, 0.0 | 0.5523 / 0.5541, 0.2 | 0.5513 / 0.5525, 0.5 | 2.19 / 2.20, 0.5 | 8.66 / 8.70, 1.1 | 2.93 / 3.18, 6.1 | 11.09 / 11.14, 1.4 | 0.17 | 1.05 / 1.05, 0.1 | 1.16 / 1.17, 1.9 | 1.08 / 1.08, 0.2 | 3.46 / 3.47, 0.2 | 4.59 / 4.78, 23.4 | 0.22 |
| `sort_u32_sorted` | 1MiB | 0.5416 / 0.5420, 0.0 | 0.5435 / 0.5452, 0.1 | 0.5437 / 0.5447, 0.4 | 2.18 / 2.19, 0.7 | 14.28 / 14.37, 0.8 | 4.09 / 4.29, 7.1 | 17.93 / 17.99, 0.0 | 0.13 | 1.07 / 1.09, 1.6 | 1.20 / 1.21, 3.2 | 1.13 / 1.14, 1.1 | 3.47 / 3.49, 0.4 | 7.17 / 7.43, 22.7 | 0.15 |
| `sort_u32_sorted` | 64MiB | 0.5153 / 0.5157, 1.0 | 0.5193 / 0.5229, 0.9 | 0.5177 / 0.5199, 0.7 | 2.12 / 2.14, 1.2 | 27.37 / 27.50, 3.6 | 5.46 / 5.55, 2.3 | 24.74 / 24.94, 0.6 | 0.09 | 1.01 / 1.02, 0.8 | 1.13 / 1.14, 1.2 | 1.05 / 1.05, 0.4 | 3.35 / 3.36, 0.4 | 9.60 / 9.77, 28.4 | 0.10 |
| `sort_u32_equal` | 16KiB | 2.11 / 2.12, 1.3 | 2.15 / 2.17, 1.4 | 2.48 / 2.51, 3.3 | 7.91 / 7.95, 0.8 | 15.70 / 15.79, 0.6 | 4.70 / 4.77, 1.4 | 13.92 / 14.19, 7.4 | 0.44 | 3.21 / 3.21, 0.1 | 3.24 / 3.25, 0.2 | 3.55 / 3.56, 0.1 | 11.75 / 11.77, 0.3 | 19.26 / 19.78, 5.1 | 0.16 |
| `sort_u32_equal` | 1MiB | 2.10 / 2.10, 0.2 | 2.11 / 2.12, 0.4 | 2.45 / 2.46, 0.3 | 8.07 / 8.12, 0.5 | 29.88 / 30.09, 0.7 | 16.08 / 16.22, 0.8 | 32.78 / 32.91, 0.1 | 0.13 | 3.23 / 3.24, 0.2 | 3.28 / 3.28, 0.2 | 3.52 / 3.53, 0.3 | 12.12 / 12.15, 2.0 | 24.77 / 24.80, 5.9 | 0.13 |
| `sort_u32_equal` | 64MiB | 2.67 / 2.69, 0.2 | 2.66 / 2.68, 0.3 | 2.73 / 2.77, 0.8 | 8.54 / 8.58, 0.5 | 44.29 / 44.42, 0.3 | 16.49 / 16.68, 1.0 | 39.77 / 39.84, 0.0 | 0.16 | 3.96 / 3.97, 0.2 | 3.97 / 3.97, 0.3 | 4.06 / 4.07, 0.5 | 12.44 / 12.47, 0.1 | 24.85 / 25.18, 10.2 | 0.16 |
| `sort_u64_random` | 16KiB | 3.27 / 3.30, 2.0 | 3.81 / 3.85, 1.7 | 4.28 / 4.38, 13.6 | 16.54 / 16.64, 0.7 | 14.51 / 14.57, 0.6 | 6.96 / 7.01, 0.4 | 16.99 / 17.26, 6.7 | 0.47 | 6.63 / 6.65, 0.3 | 7.06 / 7.16, 0.5 | 7.14 / 7.18, 0.2 | 24.61 / 24.66, 0.3 | 34.12 / 35.00, 3.1 | 0.19 |
| `sort_u64_random` | 1MiB | 4.87 / 4.88, 0.2 | 5.38 / 5.40, 0.3 | 6.07 / 6.10, 0.8 | 22.29 / 22.54, 1.3 | 29.44 / 29.68, 1.0 | 37.38 / 38.43, 2.7 | 57.69 / 58.02, 0.2 | 0.16 | 9.05 / 9.09, 0.4 | 9.51 / 9.55, 0.6 | 9.73 / 9.79, 0.5 | 33.51 / 33.56, 0.2 | 57.84 / 60.13, 3.7 | 0.15 |
| `sort_u64_random` | 64MiB | 11.77 / 11.83, 0.3 | 12.02 / 12.08, 0.4 | 12.61 / 12.77, 1.0 | 28.67 / 28.95, 1.1 | 46.16 / 46.34, 0.4 | 50.65 / 52.01, 3.4 | 78.65 / 78.90, 0.2 | 0.26 | 16.44 / 16.55, 0.5 | 16.99 / 17.06, 0.3 | 17.28 / 17.33, 0.2 | 43.66 / 43.86, 0.3 | 79.05 / 82.21, 1.9 | 0.20 |
| `sort_u64_sorted` | 16KiB | 0.2351 / 0.2353, 0.1 | 0.5940 / 0.5976, 0.5 | 0.5927 / 0.5943, 0.2 | 2.06 / 2.07, 9.2 | 7.93 / 7.97, 0.6 | 2.74 / 3.03, 6.9 | 9.95 / 10.01, 1.4 | 0.08 | 1.10 / 1.10, 0.3 | 1.19 / 1.19, 0.9 | 1.18 / 1.19, 0.8 | 3.58 / 3.59, 0.3 | 4.15 / 4.52, 11.4 | 0.24 |
| `sort_u64_sorted` | 1MiB | 0.2209 / 0.2214, 0.1 | 0.5716 / 0.5738, 0.6 | 0.5837 / 0.5875, 0.4 | 2.04 / 2.04, 9.7 | 15.84 / 15.96, 0.8 | 3.91 / 3.94, 0.7 | 16.82 / 16.87, 0.3 | 0.06 | 1.15 / 1.17, 1.8 | 1.25 / 1.28, 2.1 | 1.26 / 1.28, 1.4 | 3.59 / 3.60, 0.5 | 6.44 / 6.56, 4.1 | 0.18 |
| `sort_u64_sorted` | 64MiB | 0.3188 / 0.3202, 4.5 | 0.5214 / 0.5262, 0.6 | 0.5260 / 0.5315, 0.2 | 1.92 / 1.94, 9.8 | 30.58 / 30.78, 3.5 | 5.74 / 5.76, 0.5 | 23.68 / 23.84, 0.3 | 0.06 | 1.08 / 1.09, 2.4 | 1.19 / 1.22, 2.0 | 1.21 / 1.22, 0.5 | 3.36 / 3.37, 0.5 | 10.10 / 10.22, 35.5 | 0.11 |
| `sort_u64_equal` | 16KiB | 2.10 / 2.11, 2.0 | 2.25 / 2.27, 4.0 | 2.56 / 2.61, 5.5 | 7.89 / 7.95, 0.7 | 14.15 / 14.22, 0.5 | 4.53 / 4.57, 2.0 | 12.63 / 12.78, 7.1 | 0.46 | 3.42 / 3.42, 0.3 | 3.47 / 3.48, 0.2 | 3.71 / 3.72, 0.2 | 11.89 / 11.92, 0.2 | 12.72 / 16.24, 26.4 | 0.21 |
| `sort_u64_equal` | 1MiB | 2.14 / 2.15, 0.5 | 2.25 / 2.26, 0.3 | 2.53 / 2.54, 0.3 | 7.81 / 7.85, 0.9 | 28.98 / 29.24, 0.9 | 15.33 / 15.38, 0.2 | 31.35 / 31.42, 0.1 | 0.14 | 3.48 / 3.49, 0.6 | 3.49 / 3.50, 0.4 | 3.68 / 3.71, 0.8 | 12.18 / 12.22, 0.2 | 23.54 / 23.96, 2.4 | 0.15 |
| `sort_u64_equal` | 64MiB | 3.47 / 3.51, 0.8 | 3.53 / 3.56, 0.2 | 3.56 / 3.59, 1.0 | 9.12 / 9.22, 1.2 | 45.95 / 46.19, 0.6 | 16.35 / 16.64, 1.3 | 38.66 / 38.81, 0.2 | 0.21 | 5.22 / 5.24, 0.4 | 5.22 / 5.24, 0.4 | 5.31 / 5.34, 0.4 | 13.32 / 13.37, 0.4 | 25.45 / 25.85, 1.6 | 0.20 |
| `list_append` | 16KiB | 0.9559 / 0.9585, 2.8 | 0.9583 / 1.06, 9.8 | 0.9713 / 0.9811, 1.7 | 2.90 / 2.91, 2.9 | 0.5529 / 0.5608, 1.4 | 3.11 / 3.14, 0.3 | 1.16 / 1.17, 2.6 | **1.71** | 1.71 / 1.71, 0.1 | 1.86 / 1.86, 0.1 | 1.86 / 1.87, 0.2 | 4.51 / 4.52, 0.3 | 6.37 / 6.39, 0.6 | 0.27 |
| `list_sum` | 16KiB | 0.0563 / 0.0563, 0.2 | 0.1175 / 0.1176, 0.1 | 0.2102 / 0.2112, 0.9 | 0.4170 / 0.4190, 0.4 | 0.0294 / 0.0296, 0.3 | 0.3415 / 0.3462, 1.5 | 1.46 / 1.46, 0.2 | **1.90** | 0.0974 / 0.0977, 0.6 | 0.0972 / 0.0974, 0.3 | 0.4152 / 0.4164, 0.4 | 0.5826 / 0.5850, 0.5 | 0.5823 / 0.5955, 1.4 | 0.16 |
| `list_pop` | 16KiB | 0.2353 / 0.2525, 10.0 | 0.4217 / 0.4224, 0.1 | 0.4228 / 0.4249, 0.5 | 1.25 / 1.26, 16.0 | 0.0426 / 0.0429, 1.2 | 4.97 / 4.99, 2.2 | 1.51 / 1.51, 0.4 | **5.89** | 0.4225 / 0.4233, 0.0 | 0.8753 / 0.8758, 0.1 | 0.5998 / 0.6011, 0.3 | 2.59 / 2.63, 1.6 | 9.39 / 9.39, 0.1 | 0.05 |
| `list_append` | 1MiB | 2.76 / 2.80, 1.4 | 2.80 / 2.81, 0.3 | 2.80 / 2.82, 0.6 | 4.64 / 4.65, 0.9 | 3.90 / 3.93, 2.4 | 2.81 / 3.13, 0.7 | 2.62 / 2.91, 5.3 | 0.96 | 6.37 / 6.51, 0.6 | 6.63 / 6.69, 3.9 | 6.66 / 6.70, 0.2 | 8.04 / 8.07, 0.8 | 6.56 / 7.44, 2.4 | 0.88 |
| `list_sum` | 1MiB | 0.0630 / 0.0634, 1.6 | 0.1184 / 0.1187, 0.5 | 0.2089 / 0.2100, 0.1 | 0.4154 / 0.4183, 0.8 | 0.0609 / 0.0615, 1.6 | 0.3414 / 0.3448, 0.8 | 1.46 / 1.46, 0.1 | 1.03 | 0.1134 / 0.1140, 0.7 | 0.1141 / 0.1144, 0.5 | 0.4176 / 0.4180, 0.2 | 0.5768 / 0.5782, 0.1 | 0.5781 / 0.5785, 0.5 | 0.20 |
| `list_pop` | 1MiB | 0.2205 / 0.2210, 2.7 | 0.4166 / 0.4177, 0.1 | 0.4176 / 0.4187, 0.3 | 1.24 / 1.25, 0.6 | 0.0623 / 0.0629, 0.8 | 0.9105 / 1.25, 37.3 | 1.50 / 1.50, 0.1 | **3.51** | 0.4236 / 0.4241, 0.2 | 1.11 / 1.18, 105.2 | 0.6134 / 0.6888, 7.7 | 2.54 / 2.57, 1.3 | 2.56 / 2.56, 0.0 | 0.17 |
| `list_append` | 64MiB | 1.85 / 1.92, 7.3 | 1.84 / 1.86, 4.1 | 1.86 / 2.00, 7.6 | 3.82 / 4.03, 3.3 | 2.03 / 2.06, 1.8 | 2.46 / 2.57, 1.3 | 2.54 / 2.63, 0.3 | 0.93 | 4.46 / 4.97, 3.7 | 4.97 / 5.09, 4.4 | 4.91 / 5.07, 4.7 | 6.39 / 6.49, 2.8 | 4.35 / 4.82, 3.2 | 1.03 |
| `list_sum` | 64MiB | 0.3057 / 0.3066, 0.2 | 0.3045 / 0.3059, 0.2 | 0.3049 / 0.3069, 0.8 | 0.4197 / 0.4239, 1.0 | 0.3046 / 0.3087, 1.6 | 0.3478 / 0.3496, 0.2 | 1.45 / 1.46, 0.1 | 0.99 | 0.4173 / 0.4187, 0.0 | 0.4180 / 0.4184, 0.1 | 0.6775 / 0.6807, 0.5 | 0.7263 / 0.7287, 0.3 | 0.7104 / 0.7146, 7.4 | 0.59 |
| `list_pop` | 64MiB | 0.3028 / 0.3040, 0.3 | 0.4235 / 0.4243, 0.1 | 0.4252 / 0.4272, 0.6 | 1.23 / 1.24, 0.7 | 0.3036 / 0.3083, 1.6 | 0.9484 / 0.9526, 0.2 | 1.51 / 1.52, 0.8 | 0.99 | 0.6217 / 0.6240, 0.0 | 1.13 / 1.23, 101.2 | 0.9353 / 2.01, 130.7 | 2.58 / 2.59, 0.2 | 2.56 / 2.56, 0.2 | 0.24 |
| `map_insert` | 512 | 10.48 / 10.61, 2.0 | 11.79 / 12.09, 10.8 | 11.56 / 11.75, 4.2 | 24.83 / 25.33, 2.5 | 22.41 / 22.58, 4.0 | 42.50 / 43.03, 1.2 | 8.42 / 8.54, 1.4 | **1.24** | 21.11 / 22.16, 9.8 | 22.02 / 22.24, 10.6 | 22.51 / 23.45, 7.1 | 48.57 / 49.22, 0.6 | 87.68 / 88.00, 1.3 | 0.25 |
| `map_find` | 512 | 5.15 / 5.16, 1.4 | 5.13 / 5.49, 7.4 | 5.12 / 5.20, 3.8 | 14.34 / 14.39, 2.0 | 2.66 / 2.67, 0.4 | 2.09 / 2.14, 2.6 | 2.91 / 2.92, 0.1 | **2.41** | 9.62 / 10.04, 4.8 | 9.50 / 9.70, 1.8 | 9.59 / 9.62, 1.3 | 25.22 / 25.42, 3.3 | 3.85 / 3.91, 4.8 | **2.57** |
| `map_miss` | 512 | 3.48 / 3.50, 5.7 | 3.55 / 3.62, 6.7 | 3.45 / 3.50, 8.8 | 9.70 / 9.79, 0.5 | 3.43 / 3.45, 0.6 | 8.64 / 8.73, 366.0 | 2.41 / 2.43, 0.2 | **1.44** | 6.26 / 6.36, 22.1 | 5.60 / 5.76, 3.6 | 5.81 / 5.93, 1.9 | 19.15 / 19.73, 2.9 | 23.34 / 23.70, 1.4 | 0.27 |
| `map_remove` | 512 | 11.71 / 11.76, 3.2 | 11.93 / 12.41, 6.7 | 11.95 / 12.42, 5.2 | 26.87 / 27.27, 1.5 | 13.03 / 13.12, 0.7 | 2.89 / 2.91, 1.8 | 3.71 / 3.83, 5.4 | **4.04** | 18.59 / 19.16, 8.9 | 18.52 / 18.95, 5.6 | 18.73 / 19.18, 4.6 | 50.89 / 53.97, 6.4 | 5.20 / 5.22, 3.8 | **3.67** |
| `map_insert` | 32768 | 32.01 / 32.16, 0.6 | 33.08 / 33.34, 0.5 | 34.17 / 34.45, 0.9 | 44.44 / 44.68, 1.4 | 42.33 / 42.72, 0.9 | 19.08 / 20.96, 7.1 | 22.35 / 23.19, 4.2 | **1.53** | 53.44 / 53.70, 1.4 | 54.41 / 54.60, 0.5 | 56.27 / 56.57, 0.1 | 73.88 / 74.33, 0.6 | 34.77 / 38.45, 1.5 | **1.40** |
| `map_find` | 32768 | 10.09 / 10.15, 2.3 | 9.56 / 10.08, 4.4 | 8.43 / 9.90, 9.0 | 17.47 / 17.69, 3.8 | 3.39 / 3.46, 2.1 | 3.83 / 3.92, 7.2 | 7.05 / 7.25, 0.7 | **2.93** | 19.57 / 19.64, 1.6 | 19.13 / 19.26, 0.7 | 19.15 / 19.38, 0.5 | 29.29 / 29.76, 2.0 | 12.96 / 13.55, 3.5 | **1.45** |
| `map_miss` | 32768 | 9.09 / 9.22, 1.6 | 9.31 / 9.53, 1.8 | 8.92 / 9.27, 17.0 | 16.12 / 16.31, 0.8 | 4.32 / 4.38, 1.7 | 3.07 / 3.29, 66.7 | 6.61 / 6.79, 1.0 | **2.80** | 19.53 / 19.71, 1.4 | 19.12 / 19.23, 0.9 | 19.23 / 19.35, 1.4 | 26.78 / 27.85, 3.5 | 15.02 / 15.05, 0.1 | **1.31** |
| `map_remove` | 32768 | 28.71 / 29.03, 2.4 | 29.26 / 29.64, 2.8 | 29.47 / 29.84, 1.4 | 41.98 / 42.25, 0.5 | 33.49 / 33.89, 2.0 | 5.12 / 5.30, 4.4 | 8.72 / 8.91, 1.4 | **5.48** | 46.51 / 46.95, 1.5 | 46.26 / 46.31, 0.7 | 46.86 / 47.37, 0.6 | 67.65 / 68.17, 0.8 | 13.55 / 13.64, 1.4 | **3.44** |
| `map_insert` | 2097152 | 51.19 / 52.13, 1.1 | 52.01 / 52.97, 2.3 | 53.47 / 53.91, 1.3 | 71.59 / 74.00, 3.3 | 249.3 / 259.5, 2.6 | 54.11 / 56.09, 1.0 | 49.86 / 51.03, 2.1 | 1.02 | 107.0 / 108.0, 1.3 | 107.1 / 108.4, 1.0 | 110.3 / 111.3, 0.5 | 150.6 / 152.0, 1.0 | 102.2 / 107.3, 2.7 | 1.01 |
| `map_find` | 2097152 | 57.74 / 58.07, 0.2 | 56.80 / 57.22, 0.3 | 57.10 / 57.92, 0.7 | 91.88 / 93.87, 2.7 | 28.27 / 28.52, 0.2 | 38.34 / 38.65, 0.5 | 43.44 / 43.90, 0.8 | **2.04** | 119.2 / 119.5, 0.2 | 119.2 / 119.3, 0.1 | 119.8 / 120.2, 0.2 | 135.8 / 136.3, 0.4 | 69.70 / 73.34, 6.6 | **1.63** |
| `map_miss` | 2097152 | 33.43 / 33.72, 0.3 | 33.82 / 33.97, 0.7 | 33.77 / 34.22, 0.8 | 48.73 / 50.03, 2.5 | 37.33 / 38.05, 1.8 | 29.13 / 29.46, 0.8 | 36.44 / 36.68, 0.4 | 1.14 | 66.53 / 66.81, 0.2 | 66.96 / 67.09, 0.2 | 67.35 / 67.57, 0.2 | 86.35 / 86.93, 0.6 | 56.61 / 60.48, 6.9 | 1.10 |
| `map_remove` | 2097152 | 131.3 / 133.4, 1.7 | 130.1 / 131.3, 2.2 | 130.1 / 132.7, 1.7 | 179.5 / 184.8, 3.2 | 202.9 / 207.1, 1.9 | 48.47 / 48.74, 0.5 | 52.28 / 52.81, 0.7 | **2.74** | 218.5 / 219.0, 0.1 | 218.1 / 218.5, 0.2 | 220.0 / 220.8, 0.5 | 271.6 / 272.3, 0.7 | 81.95 / 88.23, 7.8 | **2.48** |
| `crc32_textbook` | 16KiB |  |  |  |  | 1.66 / 1.66, 0.5 | 1.78 / 1.78, 0.4 | 1.66 / 1.67, 0.1 |  |  |  |  |  | 2.58 / 2.58, 0.1 |  |
| `crc32_textbook` | 1MiB |  |  |  |  | 1.66 / 1.67, 0.5 | 1.66 / 1.67, 0.7 | 1.66 / 1.67, 0.1 |  |  |  |  |  | 2.30 / 2.30, 0.0 |  |
| `crc32_textbook` | 64MiB |  |  |  |  | 1.66 / 1.67, 0.7 | 1.66 / 1.67, 0.8 | 1.67 / 1.67, 0.2 |  |  |  |  |  | 2.30 / 2.30, 0.0 |  |
| `big_product_textbook` | 256bit |  |  |  |  | 17.34 / 17.44, 0.6 |  |  |  |  |  |  |  |  |  |
| `big_product_textbook` | 4096bit |  |  |  |  | 3045 / 3059, 0.6 |  |  |  |  |  |  |  |  |  |
| `big_product_textbook` | 8192bit |  |  |  |  | 12522 / 12585, 0.6 |  |  |  |  |  |  |  |  |  |
| `big_divide_textbook` | 256bit |  |  |  |  | 36.69 / 37.15, 1.8 |  |  |  |  |  |  |  |  |  |
| `big_divide_textbook` | 4096bit |  |  |  |  | 1190 / 1195, 0.6 |  |  |  |  |  |  |  |  |  |
| `big_divide_textbook` | 16384bit |  |  |  |  | 16788 / 16872, 0.5 |  |  |  |  |  |  |  |  |  |
| `big_to_text_textbook` | 256bit |  |  |  |  | 116.5 / 116.8, 0.1 |  |  |  |  |  |  |  |  |  |
| `big_to_text_textbook` | 4096bit |  |  |  |  | 7475 / 7512, 0.6 |  |  |  |  |  |  |  |  |  |
| `big_to_text_textbook` | 16384bit |  |  |  |  | 128858 / 129477, 0.5 |  |  |  |  |  |  |  |  |  |
| `big_from_text_textbook` | 256bit |  |  |  |  | 64.17 / 64.48, 0.4 |  |  |  |  |  |  |  |  |  |
| `big_from_text_textbook` | 4096bit |  |  |  |  | 2558 / 2564, 0.2 |  |  |  |  |  |  |  |  |  |
| `big_from_text_textbook` | 16384bit |  |  |  |  | 31327 / 31481, 0.6 |  |  |  |  |  |  |  |  |  |
