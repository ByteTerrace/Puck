# map-call: mapping emitted code and calling across modules

`dotnet run mapcall.cs`. Each row: 300 iterations, first 20 dropped; microseconds, median / p90 / max.

Windows 11 26300, Ryzen 7 7800X3D (VirtualAlloc RW, copy, VirtualProtect RX + FlushInstructionCache, call, VirtualFree):

| size | map+copy | protect+flush | first call | unmap |
|---|---|---|---|---|
| 4 KiB | 1.9 / 3.3 / 5.0 | 1.5 / 1.5 / 6.3 | 0.0 / 0.1 / 0.1 | 1.9 / 2.1 / 4.3 |
| 64 KiB | 17.4 / 22.6 / 40.9 | 2.4 / 2.4 / 6.2 | 0.0 / 0.1 / 0.1 | 3.9 / 4.1 / 8.8 |
| 1 MiB | 101.7 / 128.7 / 409.9 | 11.2 / 11.5 / 19.3 | 0.0 / 0.1 / 0.1 | 19.0 / 22.8 / 27.6 |

WSL 2 (kernel 6.18.58.1), Ubuntu 24.04, .NET 10.0.114, same CPU (mmap RW, copy, mprotect RX, call, munmap):

| size | map+copy | protect | first call | unmap |
|---|---|---|---|---|
| 4 KiB | 5.5 / 5.7 / 64.5 | 2.2 / 2.2 / 4.4 | 0.0 / 0.1 / 0.1 | 2.8 / 2.9 / 13.3 |
| 64 KiB | 31.4 / 32.6 / 54.5 | 3.2 / 3.3 / 11.0 | 0.0 / 0.1 / 0.1 | 5.7 / 7.0 / 26.1 |
| 1 MiB | 314.5 / 467.8 / 846.1 | 7.6 / 13.8 / 22.3 | 0.0 / 0.1 / 0.1 | 43.7 / 62.4 / 101.7 |

Calls between modules: an emitted loop calling an emitted `x + 1` 200 M times, median of 5 runs (min, max):

| | Windows | WSL |
|---|---|---|
| indirect through a loader-patched slot (`call [rip+slot]`) | 1.254 ns (1.237, 1.308) | 1.122 ns (1.106, 1.179) |
| direct (`call rel32`) | 1.075 ns (1.030, 1.122) | 1.108 ns (1.097, 1.112) |

Reading: mapping is page-fault bound (first touch of the copy), microseconds for a module the slice's size; a call through an
import slot costs at most 0.2 ns over a direct call. Neither constrains the loader's design. WSL is a VM; the Steam Machine
and the Deck should repeat the Linux rows (`dotnet run mapcall.cs` needs a .NET 10+ SDK there, or read them from the stub).
