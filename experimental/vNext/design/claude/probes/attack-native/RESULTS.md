# Bound slots, foreign worker and two renames

Windows 11 build 26300, SDK 11.0.101, `a74601a3439b020a59f8471a0b9c81afcc433238`. From `design/probes` run

```powershell
puck lease build --holder vnext-attack-claude -- dotnet run -c Release --file attack-native/native.cs
```

Observed

```text
page=4096, reservation granularity=65536
A=11, B reusing A=11, B mapped separately=22, A again=11
OS worker entry rsp%16=8, MXCSR=1F80, marker=42
MEM_RELEASE interior=False, error=487
stop after rename: live=False, prev=True, next=True
next update with existing prev=False, error=183
```

One reservation, two identical RIP-relative tail calls and distinct read-only slot pages. The shared client still reaches A. Only a full reservation release succeeded. The Windows thread pool called the emitted leaf with explicit context in RDX. This tests entry and drain, not reentrant unload or nonleaf unwinding.

Two disposable apphost copies on the same volume stand in for verified binaries. With the first executable running, `MoveFileExW` with `MOVEFILE_WRITE_THROUGH` successfully renamed it. The intermediate observation models interruption. Continuing successfully installed the second. Leaving the backup in place blocked repeating the same first rename (already exists). No machine install was touched.
