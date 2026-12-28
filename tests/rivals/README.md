# Puck beside C++ and C#

The same work on what every runtime has: a program in [Puck](puck/rivals.puck), one in [C++](cpp/rivals.cpp) and one in
[C#](csharp/rivals.cs). Each prints a digest of every result, and the three have to agree. No time has been taken yet.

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

Whether Native AOT links on the Deck is not known.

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

Least and median nanoseconds for each operation.

| Machine | Core | Clock | Commit of Puck | Clang | .NET SDK and runtime |
|---|---|---|---|---|---|
| Steam Machine, Zen 4 | | | | | |
| Deck, Zen 2 | | | | not there | |

| Row | Size | Zen 4 Puck | Zen 4 C++ | Zen 4 C# JIT | Zen 4 C# AOT | Zen 2 Puck | Zen 2 C# JIT |
|---|---|---|---|---|---|---|---|
| `sha256` | 16KiB | | | | | | |
| `sha256` | 1MiB | | | | | | |
| `sha256` | 64MiB | | | | | | |
| `sha256_software` | 16KiB | | | | | | |
| `sha256_software` | 1MiB | | | | | | |
| `sha256_software` | 64MiB | | | | | | |
| `crc32` | 16KiB | | | | | | |
| `crc32` | 1MiB | | | | | | |
| `crc32` | 64MiB | | | | | | |
| `find` | 16KiB | | | | | | |
| `find` | 1MiB | | | | | | |
| `find` | 64MiB | | | | | | |
| `big_product` | 256bit | | | | | | |
| `big_product` | 4096bit | | | | | | |
| `big_product` | 8192bit | | | | | | |
| `big_divide` | 256bit | | | | | | |
| `big_divide` | 4096bit | | | | | | |
| `big_divide` | 16384bit | | | | | | |
| `big_to_text` | 256bit | | | | | | |
| `big_to_text` | 4096bit | | | | | | |
| `big_to_text` | 16384bit | | | | | | |
| `big_from_text` | 256bit | | | | | | |
| `big_from_text` | 4096bit | | | | | | |
| `big_from_text` | 16384bit | | | | | | |
| `sort_u32_random` | 16KiB | | | | | | |
| `sort_u32_random` | 1MiB | | | | | | |
| `sort_u32_random` | 64MiB | | | | | | |
| `sort_u32_sorted` | 16KiB | | | | | | |
| `sort_u32_sorted` | 1MiB | | | | | | |
| `sort_u32_sorted` | 64MiB | | | | | | |
| `sort_u32_equal` | 16KiB | | | | | | |
| `sort_u32_equal` | 1MiB | | | | | | |
| `sort_u32_equal` | 64MiB | | | | | | |
| `sort_u64_random` | 16KiB | | | | | | |
| `sort_u64_random` | 1MiB | | | | | | |
| `sort_u64_random` | 64MiB | | | | | | |
| `sort_u64_sorted` | 16KiB | | | | | | |
| `sort_u64_sorted` | 1MiB | | | | | | |
| `sort_u64_sorted` | 64MiB | | | | | | |
| `sort_u64_equal` | 16KiB | | | | | | |
| `sort_u64_equal` | 1MiB | | | | | | |
| `sort_u64_equal` | 64MiB | | | | | | |
| `list_append` | 16KiB | | | | | | |
| `list_sum` | 16KiB | | | | | | |
| `list_pop` | 16KiB | | | | | | |
| `list_append` | 1MiB | | | | | | |
| `list_sum` | 1MiB | | | | | | |
| `list_pop` | 1MiB | | | | | | |
| `list_append` | 64MiB | | | | | | |
| `list_sum` | 64MiB | | | | | | |
| `list_pop` | 64MiB | | | | | | |
| `map_insert` | 512 | | | | | | |
| `map_find` | 512 | | | | | | |
| `map_miss` | 512 | | | | | | |
| `map_remove` | 512 | | | | | | |
| `map_insert` | 32768 | | | | | | |
| `map_find` | 32768 | | | | | | |
| `map_miss` | 32768 | | | | | | |
| `map_remove` | 32768 | | | | | | |
| `map_insert` | 2097152 | | | | | | |
| `map_find` | 2097152 | | | | | | |
| `map_miss` | 2097152 | | | | | | |
| `map_remove` | 2097152 | | | | | | |
