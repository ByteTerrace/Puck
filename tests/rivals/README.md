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
- One process, one thread. The README gives the command that pins it (`taskset -c <core>`), and says that the core, its
  clock and the versions of the three go beside every number, and that only what ran on the same core is compared.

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
| `big_product` | 256, 4096, 8192 bits | one product | C++ is **written here** as Puck has it: six or four rows of products at a time, and Karatsuba from 32 words on. Puck and C++ write into memory of the caller, and a `BigInteger` is new for each result. Puck's `BigIntegers` takes no view of more than 256 words (16,384 bits), so there is no product above 8,192 bits and nothing of 65,536. |
| `big_divide` | 256, 4096, 16384 bits | one quotient with remainder | The divisor has half the bits. C++ is **written here** as Puck has it: Knuth's algorithm D, with each word of the quotient from a reciprocal and not from a division. Memory as above. |
| `big_to_text`, `big_from_text` | 256, 4096, 16384 bits | one conversion | C++ is **written here** as Puck has it: long numbers are split in halves, and digits come from products alone. C# makes and reads a `string` of UTF-16; the other two use bytes. |
| `big_product_textbook`, `big_divide_textbook`, `big_to_text_textbook`, `big_from_text_textbook` | as above | as above | C++ alone, **written here**: schoolbook, algorithm D with a division for each word, and 19 digits at a time, quadratic. The digests are those of the rows above. |
| `sort_u32_*`, `sort_u64_*` | 16KiB, 1MiB, 64MiB of keys | a key | `random`, `sorted`, and `equal` with 16 values. `Sorts.sort` is stable, sorts numbers by their digits, and takes a second buffer in each call and gives it back. `std::stable_sort` is stable and takes its own. `Span.Sort` is not stable and sorts in place. With keys that are only numbers no result shows the difference. |
| `list_append`, `list_sum`, `list_pop` | 16KiB, 1MiB, 64MiB of `u64` | an element | `Lists.List` that grows through `Growable.push` from a heap, `std::vector`, `List<ulong>`. `list_append` begins with an empty list. Puck and C++ give the one of the call before back in the timed part; C# leaves it to the collector, which runs in later calls. `list_pop` reads and removes the last element. |
| `map_insert`, `map_find`, `map_miss` | 512, 32768, 2097152 entries | a key | `map_insert` begins with an empty map, as `list_append` does. `map_find` asks in another order than the keys went in. `Maps.Map` keeps its entries in a list, in order, beside an index with open addressing, and hashes with a number that each process draws. `std::unordered_map` chains a node for each entry, and `std::hash` of a number is believed to be the number. `Dictionary` is believed to chain within arrays. The keys are drawn at random. |
| `map_remove` | the same | one removal | Removes half of the keys. `Maps.swap_remove`, which moves the last entry into the gap: `Maps.remove` keeps the order, which the other two do not promise. |

`Span.Sort`, `BigInteger`, `List`, `Dictionary` and `IndexOf` are believed to be managed code. Memory and its collection
are the runtime's, which is native code, and large copies are believed to go to the C library's.

## How a row is timed

All three do the same. A row first runs for 0.2 s, and once at least, for nothing; C# runs 0.5 s, so that the tiered JIT
has replaced its first code. Then come 7 repeats of 0.2 s at least. A row whose operation changes its input (the sorts,
`list_pop`, `map_remove`) restores it outside the timed part and takes the clock around each call, whose cost is in the
number. The others take it around chunks of calls of about a millisecond. Every call goes through a pointer or a
delegate. C# collects garbage before each row.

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
The rows of 64 MiB take several times that in memory.

Pin the whole process to one fast core, and leave the other thread of that core and the machine idle. On the Steam
Machine `taskset -c 4` is a Zen 4 core and not a Zen 4c one; on the Deck all cores are alike, here core 2
([the machines](../../src/puckc/README.md#the-machines-that-measure)).

`dotnet build` leaves servers running. End them before any time is taken: `dotnet build-server shutdown`.

Steam Machine:

    taskset -c 4 out/rivals/puck-zen4 > out/rivals/puck.txt
    taskset -c 4 out/rivals/rivals-cpp > out/rivals/cpp.txt
    taskset -c 4 dotnet out/rivals/dotnet/bin/rivals/release/rivals.dll > out/rivals/csharp.txt
    taskset -c 4 out/rivals/aot/publish/rivals/release_linux-x64/rivals > out/rivals/aot.txt

Deck:

    taskset -c 2 out/rivals/puck-zen2 > out/rivals/puck.txt
    taskset -c 2 dotnet out/rivals/dotnet/bin/rivals/release/rivals.dll > out/rivals/csharp.txt

Then hold the digests together, on the Deck without the two files that are not there. This prints nothing if they agree,
and else each row with every digest that it has:

    awk '{sub(/_textbook$/, "", $1); print $1, $2, $5}' out/rivals/{puck,cpp,csharp,aot}.txt | sort -u | awk '{n[$1" "$2]++; d[$1" "$2] = d[$1" "$2]" "$3} END {for (r in n) if (n[r] > 1) print r d[r]}'

Each file has to have all of its rows, which this does not see: `wc -l` gives 63 for Puck and C#, and 78 for C++. On Windows the runs are the same commands without `taskset`.

Beside every number go the core, its clock while it ran
(`cat /sys/devices/system/cpu/cpu4/cpufreq/scaling_cur_freq`) and the versions: `git rev-parse --short HEAD`,
`clang++ --version`, `dotnet --version`, and the runtime and JIT or AOT that the C# program prints on standard error.
Only what ran on the same core is compared.

## Results

Three whole runs of each program in turn, one process at a time. Each cell has the least and the median nanoseconds for
each operation, and how much the greatest of the three medians is above the least one, in percent. The least is that of
all runs, and the median that of the three medians. `Puck : best` is Puck's median by the least median of the others,
bold above 1.2.

The program by landing 89 was not timed itself. It has the bytes of that by `puckc` dc8197ce90f8 of landing 80 (40b953c9f3) but
for one: the limit of a loop in `BigIntegers.is_clear`, which ends the program where it is reached. So its column is the run
of that program.

Three more columns have Puck by `puckc` 2436cbaf11b4 of landing 77, by `puckc` bfaa3ada60d0 of landing 75, before loops ran
in lanes, and by `puckc` 19d31acd30ce of landing 70, whose `link` left out the passes over the code. The sources of the suite
are those of cecb1a389e for every program, and the library is that of the landing. C++ and C# ran in turn with that of landing 70. The others ran alone, within the hour and a half after.

On Zen 2 the column of landing 107 is the run of the program by `puckc` 7ba06db24048 of landing 104 (966c2a808e), but for
`list_pop`: the two programs differ in `run_pop` alone, and every function lies at the same address. `list_pop` has five runs of
the program by landing 107, of that row alone, within minutes after. The program by `puckc` 5681cf95627a of landing 94
(ed921d6909) is, byte for byte, that of landing 89. These two and C# ran in turn. Two more columns are of the day before: Puck by
`puckc` bfaa3ada60d0 of landing 75, and by `puckc` 19d31acd30ce of landing 70, whose `link` left out the passes over the code.
The sources of the suite and of the library are those of cecb1a389e for every program. `Puck : C#` is the median of landing 107
by that of C#, bold above 1.2.

| Machine | Core | Clock | Commit of Puck | Clang | .NET SDK and runtime |
|---|---|---|---|---|---|
| Steam Machine, Zen 4, SteamOS 3.9.10 build 20261217.1, Linux 7.2.15-valve-stable3.9-3 | thread 4, its other thread 10 idle | 4.84 GHz | 47b68f915b (landing 89), `puckc` 1716fd5b233d | 22.1.2, libstdc++ 15 | 11.0.101, 11.0.1 |
| Deck, Zen 2, SteamOS 3.9.10 build 20261217.1, Linux 7.2.15-valve-stable3.9-3 | thread 2, its other thread 3 idle | 3.50 GHz | 4d1d70047d (landing 107), `puckc` 28713c7b98c9 | not there | 11.0.101, 11.0.1 |

| Row | Size | Zen 4 Puck of landing 89, by the run of 80 | Zen 4 Puck of landing 77 | Zen 4 Puck of landing 75 | Zen 4 Puck of landing 70, without the passes | Zen 4 C++ | Zen 4 C# JIT | Zen 4 C# AOT | Zen 4 Puck : best | Zen 2 Puck of landing 107 | Zen 2 Puck of landing 94, the program of landing 89 | Zen 2 Puck of landing 75 | Zen 2 Puck of landing 70, without the passes | Zen 2 C# JIT | Zen 2 Puck : C# |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| `sha256` | 16KiB | 0.4292 / 0.4296, 0.6 | 0.4296 / 0.4298, 0.1 | 0.4294 / 0.4303, 0.5 | 0.4323 / 0.4337, 0.2 | 3.52 / 3.53, 0.2 | 0.4376 / 0.4390, 0.4 | 0.4366 / 0.4379, 0.3 | 0.98 | 0.8452 / 0.8949, 0.1 | 0.8441 / 0.8934, 5.3 | 0.8441 / 0.8945, 0.2 | 0.8465 / 0.8948, 2.5 | 0.6213 / 0.6220, 0.2 | **1.44** |
| `sha256` | 1MiB | 0.4268 / 0.4272, 0.1 | 0.4311 / 0.4316, 0.1 | 0.4269 / 0.4272, 1.5 | 0.4283 / 0.4299, 0.5 | 3.51 / 3.52, 0.1 | 0.4186 / 0.4212, 0.7 | 0.4195 / 0.4206, 0.1 | 1.02 | 0.8406 / 0.8432, 0.2 | 0.8406 / 0.8409, 0.4 | 0.8401 / 0.8411, 0.3 | 0.8402 / 0.8409, 0.1 | 0.5809 / 0.5812, 0.0 | **1.45** |
| `sha256` | 64MiB | 0.4284 / 0.4287, 0.0 | 0.4320 / 0.4322, 0.4 | 0.4283 / 0.4294, 1.8 | 0.4306 / 0.4324, 0.1 | 3.52 / 3.53, 0.4 | 0.4196 / 0.4244, 1.1 | 0.4214 / 0.4231, 0.0 | 1.01 | 0.8408 / 0.8415, 0.1 | 0.8407 / 0.8411, 0.2 | 0.8404 / 0.8410, 0.3 | 0.8402 / 0.8408, 0.1 | 0.5802 / 0.5812, 0.1 | **1.45** |
| `sha256_software` | 16KiB | 2.59 / 2.60, 0.1 | 2.59 / 2.59, 0.2 | 2.59 / 2.60, 0.5 | 9.49 / 9.53, 0.2 | 3.52 / 3.53, 0.2 | 3.19 / 3.21, 0.5 | 3.15 / 3.16, 0.3 | 0.82 | 3.72 / 3.74, 0.2 | 3.73 / 3.74, 0.2 | 3.73 / 3.73, 0.5 | 12.09 / 12.10, 0.1 | 4.86 / 4.89, 0.2 | 0.76 |
| `sha256_software` | 1MiB | 2.58 / 2.59, 0.0 | 2.58 / 2.59, 0.2 | 2.58 / 2.59, 0.3 | 9.44 / 9.49, 0.6 | 3.50 / 3.51, 0.3 | 3.19 / 3.20, 0.6 | 3.13 / 3.14, 0.1 | 0.82 | 3.71 / 3.72, 0.5 | 3.71 / 3.73, 0.7 | 3.71 / 3.72, 0.5 | 12.04 / 12.04, 0.0 | 4.83 / 4.86, 0.6 | 0.77 |
| `sha256_software` | 64MiB | 2.59 / 2.59, 0.0 | 2.58 / 2.58, 0.2 | 2.59 / 2.59, 0.6 | 9.44 / 9.50, 0.7 | 3.52 / 3.53, 0.3 | 3.19 / 3.21, 0.7 | 3.14 / 3.15, 0.1 | 0.82 | 3.71 / 3.72, 0.5 | 3.71 / 3.73, 0.7 | 3.71 / 3.72, 0.4 | 12.03 / 12.04, 0.0 | 4.85 / 4.86, 0.3 | 0.77 |
| `crc32` | 16KiB | 0.1045 / 0.1046, 0.1 | 0.1045 / 0.1045, 0.2 | 0.1045 / 0.1047, 0.5 | 0.1238 / 0.1244, 0.6 | 0.0521 / 0.0523, 0.2 |  |  | **2.00** | 0.1496 / 0.1501, 0.4 | 0.1494 / 0.1496, 0.5 | 0.1495 / 0.1496, 0.1 | 0.1588 / 0.1590, 0.0 |  |  |
| `crc32` | 1MiB | 0.1041 / 0.1043, 0.1 | 0.1040 / 0.1041, 0.1 | 0.1040 / 0.1042, 0.2 | 0.1233 / 0.1240, 0.7 | 0.0519 / 0.0523, 1.0 |  |  | **1.99** | 0.1488 / 0.1493, 0.7 | 0.1487 / 0.1489, 0.8 | 0.1489 / 0.1491, 0.3 | 0.1574 / 0.1579, 0.3 |  |  |
| `crc32` | 64MiB | 0.1061 / 0.1063, 0.0 | 0.1061 / 0.1062, 0.2 | 0.1061 / 0.1063, 0.7 | 0.1246 / 0.1258, 1.0 | 0.0524 / 0.0529, 1.1 |  |  | **2.01** | 0.1573 / 0.1588, 0.4 | 0.1572 / 0.1587, 0.7 | 0.1587 / 0.1591, 0.3 | 0.1687 / 0.1691, 0.2 |  |  |
| `find` | 16KiB | 0.5278 / 0.5290, 0.2 | 0.5278 / 0.5281, 0.2 | 0.5286 / 0.5297, 0.3 | 0.6456 / 0.6487, 0.5 | 0.2144 / 0.2153, 0.5 | 0.0327 / 0.0344, 6.5 | 0.0262 / 0.0291, 18.6 | **18.18** | 1.14 / 1.14, 0.7 | 1.13 / 1.14, 0.9 | 1.14 / 1.14, 0.3 | 1.10 / 1.11, 1.1 | 0.0666 / 0.0684, 2.8 | **16.70** |
| `find` | 1MiB | 0.8022 / 0.8036, 0.1 | 0.7973 / 0.8000, 0.5 | 0.7988 / 0.8014, 0.2 | 0.9417 / 0.9450, 0.4 | 0.2551 / 0.2659, 7.9 | 0.0218 / 0.0219, 0.5 | 0.0307 / 0.0325, 9.7 | **36.69** | 1.31 / 1.32, 0.6 | 1.31 / 1.32, 0.6 | 1.32 / 1.33, 0.6 | 1.24 / 1.25, 0.5 | 0.0599 / 0.0727, 21.1 | **18.10** |
| `find` | 64MiB | 0.8198 / 0.8224, 0.6 | 0.8160 / 0.8171, 0.4 | 0.8182 / 0.8190, 0.5 | 0.9548 / 0.9609, 0.8 | 0.3036 / 0.3067, 1.0 | 0.0626 / 0.0628, 2.4 | 0.0824 / 0.0872, 11.6 | **13.10** | 1.31 / 1.32, 0.4 | 1.32 / 1.32, 1.0 | 1.32 / 1.33, 0.6 | 1.25 / 1.25, 0.1 | 0.0935 / 0.1022, 9.4 | **12.89** |
| `big_product` | 256bit | 17.44 / 17.48, 0.2 | 17.41 / 17.42, 1.0 | 17.52 / 17.56, 0.2 | 35.85 / 36.02, 1.1 | 9.90 / 9.97, 0.8 | 263.8 / 266.1, 0.6 | 66.65 / 67.36, 0.7 | **1.75** | 28.40 / 28.43, 0.6 | 29.23 / 29.26, 0.8 | 29.41 / 29.44, 0.1 | 57.56 / 58.85, 4.4 | 524.8 / 527.6, 4.6 | 0.05 |
| `big_product` | 4096bit | 2184 / 2189, 0.4 | 2201 / 2203, 0.4 | 2181 / 2185, 0.1 | 3989 / 4004, 0.4 | 1206 / 1211, 0.7 | 31804 / 32017, 0.3 | 3837 / 3868, 0.5 | **1.81** | 3065 / 3069, 0.9 | 3590 / 3612, 0.6 | 3624 / 3631, 0.4 | 7199 / 7217, 0.2 | 55975 / 56116, 0.3 | 0.05 |
| `big_product` | 8192bit | 6884 / 6895, 0.3 | 6926 / 6939, 0.5 | 6881 / 6900, 0.4 | 12300 / 12348, 0.5 | 3721 / 3737, 0.7 | 46952 / 70771, 2.4 | 12150 / 12235, 0.4 | **1.84** | 9346 / 9366, 0.5 | 11168 / 11190, 0.8 | 11308 / 11327, 0.3 | 22072 / 22153, 0.3 | 20524 / 117423, 7.6 | 0.08 |
| `big_divide` | 256bit | 36.84 / 36.90, 0.2 | 36.78 / 36.79, 0.2 | 34.61 / 34.68, 0.2 | 52.25 / 52.80, 1.5 | 26.45 / 26.59, 0.5 | 95.30 / 288.8, 11.0 | 92.78 / 94.17, 1.4 | **1.39** | 63.82 / 64.43, 0.8 | 71.47 / 71.70, 0.1 | 69.80 / 69.98, 0.6 | 113.3 / 114.1, 0.4 | 217.6 / 400.2, 0.2 | 0.16 |
| `big_divide` | 4096bit | 1419 / 1421, 0.5 | 1421 / 1423, 0.3 | 1481 / 1486, 0.0 | 1889 / 1893, 0.5 | 719.8 / 723.1, 0.7 | 1880 / 1905, 0.9 | 1810 / 1827, 0.1 | **1.97** | 2029 / 2030, 0.3 | 2151 / 2154, 0.2 | 2173 / 2177, 0.6 | 2917 / 2920, 0.4 | 2849 / 2872, 1.3 | 0.71 |
| `big_divide` | 16384bit | 19766 / 19777, 0.1 | 19684 / 19715, 0.3 | 20338 / 20441, 0.2 | 25471 / 25678, 1.0 | 9204 / 9277, 1.4 | 23046 / 25360, 1.7 | 21553 / 21651, 0.6 | **2.13** | 27834 / 27949, 0.5 | 29370 / 29402, 0.3 | 29511 / 29547, 0.1 | 38963 / 39050, 0.5 | 36376 / 37919, 0.3 | 0.74 |
| `big_to_text` | 256bit | 157.3 / 157.7, 0.2 | 158.9 / 159.2, 0.4 | 165.0 / 165.5, 0.2 | 177.3 / 178.3, 0.8 | 65.17 / 65.67, 1.3 | 300.0 / 303.8, 3.7 | 153.9 / 155.1, 0.2 | **2.40** | 266.4 / 267.7, 0.8 | 282.2 / 283.1, 19.0 | 277.4 / 278.3, 0.3 | 321.1 / 321.9, 0.2 | 704.3 / 710.7, 1.4 | 0.38 |
| `big_to_text` | 4096bit | 5046 / 5055, 0.7 | 5076 / 5083, 0.3 | 5165 / 5176, 0.2 | 8181 / 8214, 0.4 | 2254 / 2262, 1.4 | 13482 / 14926, 2.2 | 13422 / 13506, 0.1 | **2.23** | 7695 / 7740, 14.9 | 8484 / 8510, 0.5 | 8489 / 8505, 0.2 | 13847 / 13908, 0.4 | 19933 / 24273, 3.2 | 0.32 |
| `big_to_text` | 16384bit | 55919 / 55973, 0.1 | 55928 / 55953, 0.2 | 58700 / 58769, 0.4 | 77309 / 77750, 0.7 | 26934 / 27183, 1.2 | 77478 / 81036, 4.4 | 75766 / 76434, 0.3 | **2.06** | 81305 / 81424, 5.8 | 87928 / 88083, 0.4 | 89676 / 89769, 0.2 | 122310 / 122535, 0.4 | 114713 / 124084, 8.2 | 0.66 |
| `big_from_text` | 256bit | 47.98 / 48.08, 0.6 | 48.22 / 48.26, 0.2 | 47.73 / 47.91, 0.3 | 67.78 / 68.39, 0.1 | 31.88 / 32.06, 0.6 | 647.1 / 1802, 93.5 | 284.4 / 287.2, 0.6 | **1.50** | 86.74 / 87.77, 1.8 | 86.52 / 86.83, 0.6 | 86.30 / 86.58, 0.3 | 111.2 / 111.6, 0.9 | 1436 / 3863, 3.1 | 0.02 |
| `big_from_text` | 4096bit | 1885 / 1888, 0.1 | 1864 / 1865, 0.2 | 1899 / 1904, 0.2 | 3306 / 3326, 0.7 | 1099 / 1104, 0.7 | 31285 / 45033, 43.2 | 7333 / 7387, 0.9 | **1.71** | 2936 / 2938, 0.2 | 3194 / 3208, 0.6 | 3109 / 3118, 0.3 | 5702 / 5721, 0.4 | 92293 / 94037, 1.8 | 0.03 |
| `big_from_text` | 16384bit | 22051 / 22064, 0.0 | 21816 / 21862, 0.3 | 22233 / 22323, 0.5 | 42754 / 42943, 0.4 | 12113 / 12156, 0.4 | 43541 / 43684, 3.4 | 42020 / 42447, 0.8 | **1.82** | 32670 / 32728, 0.2 | 35344 / 35454, 0.5 | 35271 / 35324, 0.3 | 72356 / 72516, 1.0 | 68488 / 69030, 1.2 | 0.47 |
| `sort_u32_random` | 16KiB | 3.92 / 3.94, 0.7 | 4.13 / 4.18, 1.5 | 4.13 / 4.19, 14.6 | 16.22 / 16.31, 0.6 | 15.91 / 15.99, 0.5 | 7.28 / 7.59, 3.4 | 18.73 / 18.87, 0.1 | 0.52 | 6.82 / 6.89, 0.9 | 6.98 / 7.05, 0.7 | 6.86 / 6.89, 0.6 | 25.42 / 25.45, 0.2 | 39.59 / 40.21, 1.1 | 0.17 |
| `sort_u32_random` | 1MiB | 5.39 / 5.41, 0.1 | 5.58 / 5.61, 0.2 | 5.93 / 5.97, 0.4 | 22.24 / 22.32, 0.6 | 30.56 / 30.74, 0.8 | 40.20 / 42.34, 2.9 | 61.73 / 62.23, 0.4 | 0.18 | 9.14 / 9.26, 0.2 | 9.25 / 9.28, 0.6 | 9.38 / 9.43, 0.7 | 34.03 / 34.06, 0.2 | 62.34 / 62.92, 2.2 | 0.15 |
| `sort_u32_random` | 64MiB | 11.80 / 12.67, 3.6 | 12.19 / 13.09, 5.1 | 12.02 / 12.86, 3.8 | 38.17 / 38.62, 1.5 | 44.94 / 45.05, 0.3 | 54.72 / 55.97, 2.4 | 82.64 / 82.86, 0.1 | 0.28 | 16.10 / 16.15, 0.4 | 16.16 / 16.23, 0.4 | 16.20 / 16.24, 0.1 | 57.34 / 57.41, 0.1 | 84.11 / 85.13, 2.1 | 0.19 |
| `sort_u32_sorted` | 16KiB | 0.5523 / 0.5541, 0.2 | 0.5517 / 0.5524, 0.2 | 0.5513 / 0.5525, 0.5 | 2.19 / 2.20, 0.5 | 8.66 / 8.70, 1.1 | 2.93 / 3.18, 6.1 | 11.09 / 11.14, 1.4 | 0.17 | 1.08 / 1.08, 0.5 | 1.16 / 1.18, 3.9 | 1.08 / 1.08, 0.2 | 3.46 / 3.47, 0.2 | 4.55 / 4.59, 28.2 | 0.24 |
| `sort_u32_sorted` | 1MiB | 0.5435 / 0.5452, 0.1 | 0.5430 / 0.5436, 0.2 | 0.5437 / 0.5447, 0.4 | 2.18 / 2.19, 0.7 | 14.28 / 14.37, 0.8 | 4.09 / 4.29, 7.1 | 17.93 / 17.99, 0.0 | 0.13 | 1.12 / 1.13, 0.8 | 1.20 / 1.23, 2.2 | 1.13 / 1.14, 1.1 | 3.47 / 3.49, 0.4 | 6.95 / 7.49, 27.9 | 0.15 |
| `sort_u32_sorted` | 64MiB | 0.5193 / 0.5229, 0.9 | 0.5172 / 0.5233, 1.8 | 0.5177 / 0.5199, 0.7 | 2.12 / 2.14, 1.2 | 27.37 / 27.50, 3.6 | 5.46 / 5.55, 2.3 | 24.74 / 24.94, 0.6 | 0.09 | 1.04 / 1.04, 0.3 | 1.14 / 1.15, 0.7 | 1.05 / 1.05, 0.4 | 3.35 / 3.36, 0.4 | 9.43 / 9.79, 61.1 | 0.11 |
| `sort_u32_equal` | 16KiB | 2.15 / 2.17, 1.4 | 2.13 / 2.15, 1.7 | 2.48 / 2.51, 3.3 | 7.91 / 7.95, 0.8 | 15.70 / 15.79, 0.6 | 4.70 / 4.77, 1.4 | 13.92 / 14.19, 7.4 | 0.45 | 3.23 / 3.23, 0.6 | 3.25 / 3.26, 0.3 | 3.55 / 3.56, 0.1 | 11.75 / 11.77, 0.3 | 18.64 / 19.84, 10.0 | 0.16 |
| `sort_u32_equal` | 1MiB | 2.11 / 2.12, 0.4 | 2.10 / 2.10, 0.1 | 2.45 / 2.46, 0.3 | 8.07 / 8.12, 0.5 | 29.88 / 30.09, 0.7 | 16.08 / 16.22, 0.8 | 32.78 / 32.91, 0.1 | 0.13 | 3.25 / 3.26, 0.6 | 3.28 / 3.29, 0.0 | 3.52 / 3.53, 0.3 | 12.12 / 12.15, 2.0 | 24.26 / 24.86, 7.1 | 0.13 |
| `sort_u32_equal` | 64MiB | 2.66 / 2.68, 0.3 | 2.66 / 2.67, 0.7 | 2.73 / 2.77, 0.8 | 8.54 / 8.58, 0.5 | 44.29 / 44.42, 0.3 | 16.49 / 16.68, 1.0 | 39.77 / 39.84, 0.0 | 0.16 | 3.97 / 3.98, 0.7 | 3.98 / 4.00, 0.3 | 4.06 / 4.07, 0.5 | 12.44 / 12.47, 0.1 | 24.44 / 25.21, 10.9 | 0.16 |
| `sort_u64_random` | 16KiB | 3.81 / 3.85, 1.7 | 4.27 / 4.31, 2.6 | 4.28 / 4.38, 13.6 | 16.54 / 16.64, 0.7 | 14.51 / 14.57, 0.6 | 6.96 / 7.01, 0.4 | 16.99 / 17.26, 6.7 | 0.55 | 7.08 / 7.16, 1.6 | 7.06 / 7.17, 1.7 | 7.14 / 7.18, 0.2 | 24.61 / 24.66, 0.3 | 34.26 / 35.41, 0.8 | 0.20 |
| `sort_u64_random` | 1MiB | 5.38 / 5.40, 0.3 | 5.78 / 5.80, 0.3 | 6.07 / 6.10, 0.8 | 22.29 / 22.54, 1.3 | 29.44 / 29.68, 1.0 | 37.38 / 38.43, 2.7 | 57.69 / 58.02, 0.2 | 0.18 | 9.57 / 9.63, 0.4 | 9.53 / 9.60, 0.3 | 9.73 / 9.79, 0.5 | 33.51 / 33.56, 0.2 | 58.74 / 60.04, 2.6 | 0.16 |
| `sort_u64_random` | 64MiB | 12.02 / 12.08, 0.4 | 12.53 / 12.60, 1.1 | 12.61 / 12.77, 1.0 | 28.67 / 28.95, 1.1 | 46.16 / 46.34, 0.4 | 50.65 / 52.01, 3.4 | 78.65 / 78.90, 0.2 | 0.26 | 17.13 / 17.20, 0.2 | 17.11 / 17.19, 0.7 | 17.28 / 17.33, 0.2 | 43.66 / 43.86, 0.3 | 82.36 / 83.40, 2.8 | 0.21 |
| `sort_u64_sorted` | 16KiB | 0.5940 / 0.5976, 0.5 | 0.5936 / 0.5939, 0.2 | 0.5927 / 0.5943, 0.2 | 2.06 / 2.07, 9.2 | 7.93 / 7.97, 0.6 | 2.74 / 3.03, 6.9 | 9.95 / 10.01, 1.4 | 0.20 | 1.19 / 1.20, 0.3 | 1.19 / 1.20, 0.5 | 1.18 / 1.19, 0.8 | 3.58 / 3.59, 0.3 | 4.25 / 4.33, 47.9 | 0.28 |
| `sort_u64_sorted` | 1MiB | 0.5716 / 0.5738, 0.6 | 0.5748 / 0.5764, 0.3 | 0.5837 / 0.5875, 0.4 | 2.04 / 2.04, 9.7 | 15.84 / 15.96, 0.8 | 3.91 / 3.94, 0.7 | 16.82 / 16.87, 0.3 | 0.15 | 1.25 / 1.27, 1.6 | 1.24 / 1.27, 3.0 | 1.26 / 1.28, 1.4 | 3.59 / 3.60, 0.5 | 6.58 / 6.71, 60.3 | 0.19 |
| `sort_u64_sorted` | 64MiB | 0.5214 / 0.5262, 0.6 | 0.5245 / 0.5427, 3.4 | 0.5260 / 0.5315, 0.2 | 1.92 / 1.94, 9.8 | 30.58 / 30.78, 3.5 | 5.74 / 5.76, 0.5 | 23.68 / 23.84, 0.3 | 0.09 | 1.19 / 1.20, 0.7 | 1.19 / 1.20, 2.6 | 1.21 / 1.22, 0.5 | 3.36 / 3.37, 0.5 | 10.28 / 10.58, 47.3 | 0.11 |
| `sort_u64_equal` | 16KiB | 2.25 / 2.27, 4.0 | 2.27 / 2.28, 0.6 | 2.56 / 2.61, 5.5 | 7.89 / 7.95, 0.7 | 14.15 / 14.22, 0.5 | 4.53 / 4.57, 2.0 | 12.63 / 12.78, 7.1 | 0.50 | 3.48 / 3.49, 0.5 | 3.48 / 3.49, 0.4 | 3.71 / 3.72, 0.2 | 11.89 / 11.92, 0.2 | 8.85 / 11.62, 79.7 | 0.30 |
| `sort_u64_equal` | 1MiB | 2.25 / 2.26, 0.3 | 2.23 / 2.24, 0.3 | 2.53 / 2.54, 0.3 | 7.81 / 7.85, 0.9 | 28.98 / 29.24, 0.9 | 15.33 / 15.38, 0.2 | 31.35 / 31.42, 0.1 | 0.15 | 3.50 / 3.53, 0.6 | 3.50 / 3.52, 0.5 | 3.68 / 3.71, 0.8 | 12.18 / 12.22, 0.2 | 24.03 / 24.15, 6.2 | 0.15 |
| `sort_u64_equal` | 64MiB | 3.53 / 3.56, 0.2 | 3.50 / 3.52, 1.1 | 3.56 / 3.59, 1.0 | 9.12 / 9.22, 1.2 | 45.95 / 46.19, 0.6 | 16.35 / 16.64, 1.3 | 38.66 / 38.81, 0.2 | 0.21 | 5.27 / 5.28, 0.5 | 5.25 / 5.29, 0.4 | 5.31 / 5.34, 0.4 | 13.32 / 13.37, 0.4 | 25.70 / 25.85, 8.6 | 0.20 |
| `list_append` | 16KiB | 0.9583 / 1.06, 9.8 | 1.06 / 1.08, 3.6 | 0.9713 / 0.9811, 1.7 | 2.90 / 2.91, 2.9 | 0.5529 / 0.5608, 1.4 | 3.11 / 3.14, 0.3 | 1.16 / 1.17, 2.6 | **1.89** | 1.72 / 1.72, 0.7 | 1.86 / 1.87, 0.4 | 1.86 / 1.87, 0.2 | 4.51 / 4.52, 0.3 | 6.42 / 6.58, 1.6 | 0.26 |
| `list_sum` | 16KiB | 0.1175 / 0.1176, 0.1 | 0.1174 / 0.1177, 0.3 | 0.2102 / 0.2112, 0.9 | 0.4170 / 0.4190, 0.4 | 0.0294 / 0.0296, 0.3 | 0.3415 / 0.3462, 1.5 | 1.46 / 1.46, 0.2 | **3.97** | 0.0977 / 0.0981, 0.8 | 0.0973 / 0.0987, 1.4 | 0.4152 / 0.4164, 0.4 | 0.5826 / 0.5850, 0.5 | 0.5831 / 0.5999, 1.9 | 0.16 |
| `list_pop` | 16KiB | 0.4217 / 0.4224, 0.1 | 0.4225 / 0.4234, 0.4 | 0.4228 / 0.4249, 0.5 | 1.25 / 1.26, 16.0 | 0.0426 / 0.0429, 1.2 | 4.97 / 4.99, 2.2 | 1.51 / 1.51, 0.4 | **9.85** | 0.6558 / 0.6597, 0.6 | 0.8763 / 0.8803, 15.7 | 0.5998 / 0.6011, 0.3 | 2.59 / 2.63, 1.6 | 9.12 / 9.23, 3.1 | 0.07 |
| `list_append` | 1MiB | 2.80 / 2.81, 0.3 | 2.89 / 2.91, 0.5 | 2.80 / 2.82, 0.6 | 4.64 / 4.65, 0.9 | 3.90 / 3.93, 2.4 | 2.81 / 3.13, 0.7 | 2.62 / 2.91, 5.3 | 0.97 | 6.41 / 6.59, 1.3 | 6.36 / 6.75, 3.2 | 6.66 / 6.70, 0.2 | 8.04 / 8.07, 0.8 | 7.08 / 7.54, 2.7 | 0.87 |
| `list_sum` | 1MiB | 0.1184 / 0.1187, 0.5 | 0.1174 / 0.1186, 4.0 | 0.2089 / 0.2100, 0.1 | 0.4154 / 0.4183, 0.8 | 0.0609 / 0.0615, 1.6 | 0.3414 / 0.3448, 0.8 | 1.46 / 1.46, 0.1 | **1.93** | 0.1144 / 0.1151, 0.6 | 0.1142 / 0.1149, 1.1 | 0.4176 / 0.4180, 0.2 | 0.5768 / 0.5782, 0.1 | 0.5818 / 0.5839, 0.5 | 0.20 |
| `list_pop` | 1MiB | 0.4166 / 0.4177, 0.1 | 0.4167 / 0.4176, 1.0 | 0.4176 / 0.4187, 0.3 | 1.24 / 1.25, 0.6 | 0.0623 / 0.0629, 0.8 | 0.9105 / 1.25, 37.3 | 1.50 / 1.50, 0.1 | **6.64** | 0.5803 / 0.5823, 1.3 | 1.30 / 2.31, 58.5 | 0.6134 / 0.6888, 7.7 | 2.54 / 2.57, 1.3 | 2.56 / 2.57, 0.1 | 0.23 |
| `list_append` | 64MiB | 1.84 / 1.86, 4.1 | 1.90 / 1.91, 3.6 | 1.86 / 2.00, 7.6 | 3.82 / 4.03, 3.3 | 2.03 / 2.06, 1.8 | 2.46 / 2.57, 1.3 | 2.54 / 2.63, 0.3 | 0.90 | 4.63 / 5.11, 3.2 | 4.89 / 5.12, 4.1 | 4.91 / 5.07, 4.7 | 6.39 / 6.49, 2.8 | 4.46 / 4.81, 7.2 | 1.06 |
| `list_sum` | 64MiB | 0.3045 / 0.3059, 0.2 | 0.3044 / 0.3059, 0.2 | 0.3049 / 0.3069, 0.8 | 0.4197 / 0.4239, 1.0 | 0.3046 / 0.3087, 1.6 | 0.3478 / 0.3496, 0.2 | 1.45 / 1.46, 0.1 | 0.99 | 0.4244 / 0.4273, 0.7 | 0.4220 / 0.4274, 0.4 | 0.6775 / 0.6807, 0.5 | 0.7263 / 0.7287, 0.3 | 0.7243 / 0.7807, 10.3 | 0.55 |
| `list_pop` | 64MiB | 0.4235 / 0.4243, 0.1 | 0.4240 / 0.4248, 0.2 | 0.4252 / 0.4272, 0.6 | 1.23 / 1.24, 0.7 | 0.3036 / 0.3083, 1.6 | 0.9484 / 0.9526, 0.2 | 1.51 / 1.52, 0.8 | **1.38** | 0.7457 / 0.7528, 0.9 | 1.09 / 2.17, 28.1 | 0.9353 / 2.01, 130.7 | 2.58 / 2.59, 0.2 | 2.56 / 2.58, 2.2 | 0.29 |
| `map_insert` | 512 | 11.79 / 12.09, 10.8 | 11.73 / 11.81, 2.1 | 11.56 / 11.75, 4.2 | 24.83 / 25.33, 2.5 | 22.41 / 22.58, 4.0 | 42.50 / 43.03, 1.2 | 8.42 / 8.54, 1.4 | **1.42** | 21.43 / 21.93, 3.4 | 21.80 / 22.85, 8.8 | 22.51 / 23.45, 7.1 | 48.57 / 49.22, 0.6 | 88.82 / 89.74, 1.2 | 0.24 |
| `map_find` | 512 | 5.13 / 5.49, 7.4 | 5.15 / 5.19, 0.9 | 5.12 / 5.20, 3.8 | 14.34 / 14.39, 2.0 | 2.66 / 2.67, 0.4 | 2.09 / 2.14, 2.6 | 2.91 / 2.92, 0.1 | **2.56** | 9.58 / 9.65, 0.6 | 9.61 / 9.72, 3.7 | 9.59 / 9.62, 1.3 | 25.22 / 25.42, 3.3 | 3.85 / 4.03, 4.7 | **2.39** |
| `map_miss` | 512 | 3.55 / 3.62, 6.7 | 3.35 / 3.38, 1.2 | 3.45 / 3.50, 8.8 | 9.70 / 9.79, 0.5 | 3.43 / 3.45, 0.6 | 8.64 / 8.73, 366.0 | 2.41 / 2.43, 0.2 | **1.49** | 5.96 / 6.52, 9.3 | 5.90 / 5.98, 2.8 | 5.81 / 5.93, 1.9 | 19.15 / 19.73, 2.9 | 23.14 / 23.52, 2.6 | 0.28 |
| `map_remove` | 512 | 11.93 / 12.41, 6.7 | 12.05 / 12.34, 2.2 | 11.95 / 12.42, 5.2 | 26.87 / 27.27, 1.5 | 13.03 / 13.12, 0.7 | 2.89 / 2.91, 1.8 | 3.71 / 3.83, 5.4 | **4.27** | 18.34 / 18.80, 7.6 | 19.19 / 19.60, 2.6 | 18.73 / 19.18, 4.6 | 50.89 / 53.97, 6.4 | 5.22 / 5.27, 3.2 | **3.56** |
| `map_insert` | 32768 | 33.08 / 33.34, 0.5 | 33.90 / 34.11, 0.5 | 34.17 / 34.45, 0.9 | 44.44 / 44.68, 1.4 | 42.33 / 42.72, 0.9 | 19.08 / 20.96, 7.1 | 22.35 / 23.19, 4.2 | **1.59** | 54.18 / 55.09, 1.8 | 54.75 / 55.17, 0.7 | 56.27 / 56.57, 0.1 | 73.88 / 74.33, 0.6 | 36.21 / 38.65, 2.4 | **1.43** |
| `map_find` | 32768 | 9.56 / 10.08, 4.4 | 9.40 / 9.66, 6.9 | 8.43 / 9.90, 9.0 | 17.47 / 17.69, 3.8 | 3.39 / 3.46, 2.1 | 3.83 / 3.92, 7.2 | 7.05 / 7.25, 0.7 | **2.91** | 19.43 / 19.62, 1.4 | 19.36 / 19.39, 1.0 | 19.15 / 19.38, 0.5 | 29.29 / 29.76, 2.0 | 12.97 / 13.12, 1.3 | **1.49** |
| `map_miss` | 32768 | 9.31 / 9.53, 1.8 | 8.98 / 9.18, 2.5 | 8.92 / 9.27, 17.0 | 16.12 / 16.31, 0.8 | 4.32 / 4.38, 1.7 | 3.07 / 3.29, 66.7 | 6.61 / 6.79, 1.0 | **2.89** | 19.22 / 19.31, 1.1 | 19.11 / 19.19, 2.0 | 19.23 / 19.35, 1.4 | 26.78 / 27.85, 3.5 | 14.99 / 15.15, 1.1 | **1.27** |
| `map_remove` | 32768 | 29.26 / 29.64, 2.8 | 29.62 / 29.86, 1.3 | 29.47 / 29.84, 1.4 | 41.98 / 42.25, 0.5 | 33.49 / 33.89, 2.0 | 5.12 / 5.30, 4.4 | 8.72 / 8.91, 1.4 | **5.59** | 47.30 / 47.40, 0.3 | 46.44 / 46.87, 0.6 | 46.86 / 47.37, 0.6 | 67.65 / 68.17, 0.8 | 13.74 / 13.83, 0.7 | **3.43** |
| `map_insert` | 2097152 | 52.01 / 52.97, 2.3 | 52.47 / 53.07, 0.7 | 53.47 / 53.91, 1.3 | 71.59 / 74.00, 3.3 | 249.3 / 259.5, 2.6 | 54.11 / 56.09, 1.0 | 49.86 / 51.03, 2.1 | 1.04 | 108.3 / 109.3, 0.8 | 109.1 / 109.8, 1.4 | 110.3 / 111.3, 0.5 | 150.6 / 152.0, 1.0 | 104.9 / 109.4, 2.7 | 1.00 |
| `map_find` | 2097152 | 56.80 / 57.22, 0.3 | 56.76 / 57.22, 0.9 | 57.10 / 57.92, 0.7 | 91.88 / 93.87, 2.7 | 28.27 / 28.52, 0.2 | 38.34 / 38.65, 0.5 | 43.44 / 43.90, 0.8 | **2.01** | 119.9 / 120.4, 0.2 | 119.8 / 120.4, 0.2 | 119.8 / 120.2, 0.2 | 135.8 / 136.3, 0.4 | 68.85 / 73.65, 6.9 | **1.63** |
| `map_miss` | 2097152 | 33.82 / 33.97, 0.7 | 33.08 / 33.98, 2.6 | 33.77 / 34.22, 0.8 | 48.73 / 50.03, 2.5 | 37.33 / 38.05, 1.8 | 29.13 / 29.46, 0.8 | 36.44 / 36.68, 0.4 | 1.15 | 67.23 / 67.50, 0.1 | 67.42 / 67.79, 0.1 | 67.35 / 67.57, 0.2 | 86.35 / 86.93, 0.6 | 57.15 / 60.82, 6.7 | 1.11 |
| `map_remove` | 2097152 | 130.1 / 131.3, 2.2 | 130.5 / 131.7, 0.9 | 130.1 / 132.7, 1.7 | 179.5 / 184.8, 3.2 | 202.9 / 207.1, 1.9 | 48.47 / 48.74, 0.5 | 52.28 / 52.81, 0.7 | **2.69** | 219.6 / 220.7, 0.2 | 219.5 / 220.2, 0.1 | 220.0 / 220.8, 0.5 | 271.6 / 272.3, 0.7 | 82.73 / 88.76, 7.4 | **2.49** |
| `crc32_textbook` | 16KiB |  |  |  |  | 1.66 / 1.66, 0.5 | 1.78 / 1.78, 0.4 | 1.66 / 1.67, 0.1 |  |  |  |  |  | 2.58 / 2.61, 0.9 |  |
| `crc32_textbook` | 1MiB |  |  |  |  | 1.66 / 1.67, 0.5 | 1.66 / 1.67, 0.7 | 1.66 / 1.67, 0.1 |  |  |  |  |  | 2.30 / 2.31, 0.1 |  |
| `crc32_textbook` | 64MiB |  |  |  |  | 1.66 / 1.67, 0.7 | 1.66 / 1.67, 0.8 | 1.67 / 1.67, 0.2 |  |  |  |  |  | 2.30 / 2.30, 0.1 |  |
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
