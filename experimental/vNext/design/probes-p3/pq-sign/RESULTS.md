# P3 probe: post-quantum signatures on the 2060

Measured 2026-12-18 on the i5-8400 (6 cores, no SHA extensions), Windows 11 10.0.26300, .NET 11.0.1 Release:
`dotnet run -c Release` (Program.cs, .NET's providers) and `node sign.mjs` (OpenSSL 3.5.9 through node v26.14.0, which
has SLH-DSA where .NET on Windows does not). Median and max of 20 after 3 warm-ups, over a 4 KiB message (a manifest).

```
Microsoft Windows 10.0.26300; X64; .NET 11.0.1; 6 cpus; no debugger; optimized build True
MLDsa.IsSupported True, SlhDsa.IsSupported False (SlhDsa is [Experimental] SYSLIB5006 in .NET 11; MLDsa is not)
SHA-256 of 4 KiB: 10.3 us median, 12.7 us max per hash (20 samples of 1000 hashes; 397.5 MB/s)
ML-DSA-65: pk 1952 B, sk 4032 B (seed 32 B), sig 3309 B; keygen 0.860 ms median, 2.141 ms max; sign 0.536 ms median, 1.067 ms max; verify 0.096 ms median, 0.100 ms max
ML-DSA-87: pk 2592 B, sk 4896 B (seed 32 B), sig 4627 B; keygen 1.361 ms median, 4.612 ms max; sign 0.652 ms median, 2.415 ms max; verify 0.131 ms median, 0.142 ms max
SLH-DSA-SHA2-128f: not supported by .NET here (no Windows provider); pk 32 B, sk 64 B, sig 17088 B
SLH-DSA-SHA2-192f: not supported by .NET here (no Windows provider); pk 48 B, sk 96 B, sig 35664 B
SLH-DSA-SHA2-256s: not supported by .NET here (no Windows provider); pk 64 B, sk 128 B, sig 29792 B
Ed25519 (Puck's C#, BigInteger, for scale): pk 32 B, sk 32 B, sig 64 B; keygen 4.372 ms median, 4.955 ms max; sign 8.734 ms median, 9.202 ms max; verify 9.244 ms median, 9.697 ms max
===
node v26.14.0, OpenSSL 3.5.9, win32 x64
SHA-256 of 4 KiB: 9.536 us median, 10.6 us max per hash (20 samples of 1000 hashes, node call overhead included)
ml-dsa-65: sig 3309 B, spki 1974 B; keygen 0.234 ms median, 0.278 ms max; sign 0.723 ms median, 2.103 ms max; verify 0.217 ms median, 0.254 ms max
ml-dsa-87: sig 4627 B, spki 2614 B; keygen 0.317 ms median, 0.340 ms max; sign 1.284 ms median, 4.932 ms max; verify 0.330 ms median, 0.332 ms max
slh-dsa-sha2-128f: sig 17088 B, spki 50 B; keygen 1.699 ms median, 1.945 ms max; sign 39.7 ms median, 40.2 ms max; verify 2.394 ms median, 2.456 ms max
slh-dsa-sha2-192f: sig 35664 B, spki 66 B; keygen 2.476 ms median, 2.655 ms max; sign 65.4 ms median, 67.0 ms max; verify 3.474 ms median, 3.622 ms max
slh-dsa-sha2-256s: sig 29792 B, spki 82 B; keygen 103.8 ms median, 104.3 ms max; sign 1288.9 ms median, 1304.7 ms max; verify 1.728 ms median, 1.822 ms max
```

The Ed25519 line was Puck's own C# Ed25519, measured for scale before the lead's move to post-quantum signatures removed
it (and its line from Program.cs).

## What it shows

- **Measured:** .NET 11 on Windows supports ML-DSA (through Windows CNG) and not SLH-DSA: `SlhDsa.IsSupported` is false,
  and `SlhDsa` is still `[Experimental]` (SYSLIB5006) while `MLDsa` is not. A Windows publisher cannot sign or verify
  SLH-DSA through .NET; OpenSSL 3.5 on the same machine can.
- **Measured:** ML-DSA-87 signs in 0.65 ms (.NET) or 1.3 ms (OpenSSL) and verifies in 0.13 or 0.33 ms. SLH-DSA (OpenSSL)
  signs in 40 ms (SHA2-128f), 65 ms (SHA2-192f) and 1.29 s (SHA2-256s), and verifies in 2.4, 3.5 and 1.7 ms.
- **Against the 2 s edit-to-pixels budget**, one manifest signature per edit: ML-DSA and SLH-DSA-128f/192f cost under
  3.5 % of it; SLH-DSA-256s's 1.29 s sign is 65 % of it, which suits a root that signs certificates rarely, not a key
  that signs every edit.
- **Measured:** SHA-256 of 4 KiB takes 10.3 µs (398 MB/s), as wave 0's 406 MB/s found.
- **Inferred, not measured:** .NET on Linux uses OpenSSL, so `SlhDsa` should be supported there with OpenSSL 3.5 or later.
