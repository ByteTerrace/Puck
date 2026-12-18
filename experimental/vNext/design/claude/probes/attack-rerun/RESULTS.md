# Rerun of all five original probes

Original sources and checked-in products at `2dfd2047b588c840729565fe0eaa05ebb260c2da`. WSL map and launch runs and Windows startup measurements at `dfd1db712b`, same original bytes. Run from `design/probes`. Ryzen 7 7800X3D, Windows 11 26300 SDK 11.0.101, Vulkan SDK 1.4.363.1, WSL2 6.18.58.1 Ubuntu 24.04.4 SDK 10.0.114 glibc 2.39. Shared PC, GPU idle, CPU 1–15% at nearby checks. Commands shown separately for readability. Windows builds shared one build lease. NuGet audit access warnings and a trimming warning from reflection did not stop execution.

```powershell
puck lease build --holder vnext-attack-claude -- dotnet run -c Release --file hash-choice/hash.cs
puck lease build --holder vnext-attack-claude -- dotnet run -c Release --file map-call/mapcall.cs
puck lease build --holder vnext-attack-claude -- dotnet run -c Release --file native-image/emit.cs -- native-image/obj/attack
puck lease build --holder vnext-attack-claude -- dotnet run -c Release --file spirv-emit/spirv.cs -- spirv-emit/obj/attack
puck lease build --holder vnext-attack-claude -- dotnet build -c Release startup/startup.csproj
Get-FileHash native-image/obj/attack/*,native-image/out/*,spirv-emit/obj/attack/*,spirv-emit/out/*
spirv-val --target-env vulkan1.3 spirv-emit/obj/attack/shape.vert.spv
spirv-val --target-env vulkan1.3 spirv-emit/obj/attack/shape.frag.spv
./startup/time.ps1 -Exe ./startup/bin/Release/net11.0/startup.exe
puck lease gpu --holder vnext-attack-claude -- pwsh -NoProfile -Command './native-image/obj/attack/hello.exe && ./startup/time.ps1 -Exe ./native-image/obj/attack/hello.exe'
puck lease build --holder vnext-attack-claude -- wsl.exe --exec sh -c 'd=$PWD; cd /tmp; dotnet run -c Release --file "$d/map-call/mapcall.cs"'
puck lease gpu --holder vnext-attack-claude -- wsl.exe --exec sh -c 'readelf -W -d -l native-image/obj/attack/hello.elf; ./native-image/obj/attack/hello.elf'
```

- `hash-choice` found MLDsa and SlhDsa, no Ed25519, EdDsa, Ed25519PublicKey or SHA512_256 matching type names in the SHA256 assembly. This is a limited reflection test. SHA-256/512 medians over five 64 MiB inputs were 1940/743 **MiB/s** (the program prints MB/s). It discards spread. This times the OS provider.
- `native-image` matched both hashes. PE 1536 B, ELF 8689 B. Greetings and exit 0, versions 0x0040416b and 0x00403113 respectively. `readelf` gave PIE, interpreter /lib64/ld-linux-x86-64.so.2, NEEDED libc.so.6, 96 B RELA, R/RX/RW loads. The PE emitter sets 0x8160 and RW data, RX code. No actual ASLR distribution measured.
- `spirv-emit` matched both hashes. 908/464 B, both validators exited 0. Pair emission over 200 runs in µs, median 20.0, p90 22.3, min 17.3, max 4557.6. The list is sorted before printing, so the label “first” really reports max.
- `startup` milliseconds for 30 starts after three warm-ups, median / p90 / min / max. .NET 35.6 / 37.0 / 35.1 / 37.2, PE 10.5 / 11.2 / 10.0 / 11.6. A warm compiler remains reasonable. Neither starter compiles anything.

`map-call` in µs, median / p90 / max, 280 after 20 warm-ups, isolated allocations. First call median 0.0 for every row (timer resolution). Other columns follow the original order.

| OS | KiB | map and copy | protect | first call | free |
|---|---:|---|---|---|---|
| Win | 4 | 2.0/4.7/7.8 | 1.6/1.6/5.2 | 0/0.1/0.1 | 2.0/2.2/4.6 |
| Win | 64 | 16.2/22.0/31.7 | 2.4/2.5/5.1 | 0/0.1/0.1 | 3.9/4.0/10.4 |
| Win | 1024 | 101.3/127.5/160.6 | 11.6/11.9/24.8 | 0/0.1/0.1 | 19.2/22.9/29.2 |
| WSL | 4 | 5.1/5.2/34.6 | 1.9/2.0/11.1 | 0/0/0.1 | 2.6/2.7/5.4 |
| WSL | 64 | 28.7/29.7/54.4 | 2.9/3.0/153.2 | 0/0.1/0.1 | 5.3/6.3/13.7 |
| WSL | 1024 | 281.8/310.7/427.4 | 7.6/9.8/21.7 | 0/0.1/0.1 | 41.1/52.0/77.3 |

Five 200M-call runs, ns/call median (min–max). Win indirect 1.239 (1.237–1.251), direct 1.024 (1.020–1.030). WSL indirect 1.035 (1.017–1.199), direct 1.043 (1.006–1.076). One target within the same page, native conventions. Windows difference of medians 0.215 ns exceeds the stated 0.2 ns ceiling. No general upper bound follows.
