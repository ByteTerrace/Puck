# startup: can the bootstrap compiler start per edit?

`pwsh -File time.ps1 -Exe <exe>`: 30 timed process starts after 3 warm-ups, Windows 11, Ryzen 7 7800X3D, otherwise idle
desktop with other agents' sessions open.

| process | median | p90 | min | max |
|---|---|---|---|---|
| .NET 11 console app (JIT, apphost, prints one line) | 52.4 ms | 123.0 ms | 38.6 ms | 173.4 ms |
| emitted PE (native-image/out/hello.exe, loads vulkan-1.dll) | 19.7 ms | 26.8 ms | 14.1 ms | 50.7 ms |

Also: the SPIR-V emitter's first call costs 5.1 to 7.5 ms of JIT against 20 to 30 us warm (spirv-emit).

Reading: a .NET process started per edit spends half to all of the 100 ms compile budget before compiling anything, and its
JIT adds milliseconds per stage on first use. The bootstrap compiler therefore runs resident (one warm worker process per
machine that edits), not per edit.
