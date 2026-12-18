# Counterexamples and cross-OS control

At `dfd1db712b7d4b79401ff04709e456b87277a139`, from `design/probes`. Windows 11 26300, SDK 11.0.101, and WSL2 Ubuntu 24.04.4, SDK 10.0.114. Start the WSL SDK outside the repo to avoid picking up global.json's Windows SDK pin. The file and generated build products stay separate from old Puck.

```powershell
puck lease build --holder vnext-attack-claude -- dotnet run -c Release --file attack-replay/replay.cs
puck lease build --holder vnext-attack-claude -- wsl.exe --exec sh -c 'd=$PWD; cd /tmp; dotnet run -c Release --file "$d/attack-replay/replay.cs"'
```

Both printed exactly

```text
stale=False x=393 v=393
chain=D75C4EFBAC10D79AC4066DAA2851E06E8986A9FB3A36DDDD626E8E9DFEAD62DF trace=10BFFF59BC5214C19FEA6B4843DC5105A9CDDC97B951313BF3011EDED401916F
stale=True x=262 v=262
chain=D75C4EFBAC10D79AC4066DAA2851E06E8986A9FB3A36DDDD626E8E9DFEAD62DF trace=6A69CF40C484ABDD040A08988C982BB0F30C22909A0AF65900DD2E8E919E9623
first unequal tick=5001
previous snapshot expected (1,1), read (1,4)
39 different live sets -> 1 distinct pool encodings
stale handle resurrected with naive generation reset: True
```

The trace digest covers every tick digest in order. Both interpretations consume the same packed 24 bytes per tick. Index 1 selects the new or original constant at 5000. Both are legal local tables unless pinned. The hash preimage uses the same illustrative layout digest and zero genesis chain on both hosts. This is a model of §§1,3,4,9 with explicit little-endian writes and one-axis inputs. No vNext compiler or real capture exists here.

The ring example serializes the steps of one possible schedule, with a pause between component reads. The pool tests assume live count, LIFO head and increment-on-allocation. An extra occupancy encoding or a rule preventing stale generations would change those results.
