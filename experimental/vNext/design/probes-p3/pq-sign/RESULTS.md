# P3 probe: post-quantum signatures on the 2060

Measured 2026-12-18 on the i5-8400 (6 cores, no SHA extensions), Windows 11 10.0.26300, .NET 11.0.1 Release:
`dotnet run -c Release` (Program.cs: .NET's providers, and Puck's own SLH-DSA-SHA2-128s in `bootstrap/Crypto`) and
`node sign.mjs` (OpenSSL 3.5.9 through node v26.14.0, which has SLH-DSA where .NET on Windows does not). Median and max
of 20 after 3 warm-ups, over a 4 KiB message (a manifest).

```
Microsoft Windows 10.0.26300; X64; .NET 11.0.1; 6 cpus; no debugger; optimized build True
MLDsa.IsSupported True, SlhDsa.IsSupported False (SlhDsa is [Experimental] SYSLIB5006 in .NET 11; MLDsa is not)
SHA-256 of 4 KiB: 10.3 us median, 12.6 us max per hash (20 samples of 1000 hashes; 398.5 MB/s)
ML-DSA-65: pk 1952 B, sk 4032 B (seed 32 B), sig 3309 B; keygen 0.860 ms median, 2.924 ms max; sign 0.695 ms median, 1.292 ms max; verify 0.096 ms median, 0.101 ms max
ML-DSA-87: pk 2592 B, sk 4896 B (seed 32 B), sig 4627 B; keygen 1.046 ms median, 2.612 ms max; sign 0.493 ms median, 1.829 ms max; verify 0.131 ms median, 0.134 ms max
SLH-DSA-SHA2-128s: not supported by .NET here (no Windows provider); pk 32 B, sk 64 B, sig 7856 B
SLH-DSA-SHA2-128f: not supported by .NET here (no Windows provider); pk 32 B, sk 64 B, sig 17088 B
SLH-DSA-SHA2-192f: not supported by .NET here (no Windows provider); pk 48 B, sk 96 B, sig 35664 B
SLH-DSA-SHA2-256s: not supported by .NET here (no Windows provider); pk 64 B, sk 128 B, sig 29792 B
SLH-DSA-SHA2-128s (Puck's C#, bootstrap/Crypto, hedged): pk 32 B, sk 64 B, sig 7856 B; keygen 162.7 ms median, 164.0 ms max; sign 1239.2 ms median, 1244.3 ms max; verify 1.256 ms median, 1.302 ms max
===
node v26.14.0, OpenSSL 3.5.9, win32 x64
SHA-256 of 4 KiB: 9.696 us median, 10.7 us max per hash (20 samples of 1000 hashes, node call overhead included)
ml-dsa-65: sig 3309 B, spki 1974 B; keygen 0.226 ms median, 0.254 ms max; sign 0.750 ms median, 3.212 ms max; verify 0.216 ms median, 0.225 ms max
ml-dsa-87: sig 4627 B, spki 2614 B; keygen 0.317 ms median, 0.443 ms max; sign 1.160 ms median, 3.671 ms max; verify 0.330 ms median, 0.332 ms max
slh-dsa-sha2-128s: sig 7856 B, spki 50 B; keygen 108.3 ms median, 109.3 ms max; sign 822.1 ms median, 831.2 ms max; verify 0.778 ms median, 0.789 ms max
slh-dsa-sha2-128f: sig 17088 B, spki 50 B; keygen 1.709 ms median, 1.747 ms max; sign 39.7 ms median, 40.2 ms max; verify 2.360 ms median, 2.441 ms max
slh-dsa-sha2-192f: sig 35664 B, spki 66 B; keygen 2.463 ms median, 2.579 ms max; sign 65.3 ms median, 65.9 ms max; verify 3.433 ms median, 3.493 ms max
slh-dsa-sha2-256s: sig 29792 B, spki 82 B; keygen 103.5 ms median, 107.2 ms max; sign 1289.8 ms median, 1300.2 ms max; verify 1.700 ms median, 1.744 ms max
```

## What it shows

- **Measured:** .NET 11 on Windows supports ML-DSA (through Windows CNG) and not SLH-DSA: `SlhDsa.IsSupported` is false,
  and `SlhDsa` is still `[Experimental]` (SYSLIB5006) while `MLDsa` is not. A Windows publisher cannot sign or verify
  SLH-DSA through .NET; OpenSSL 3.5 on the same machine can, and so does Puck's C#.
- **The chosen pair** (choice 14): **ML-DSA-87** (public key 2,592 B, signature 4,627 B) signs in 0.49 ms and verifies in
  0.13 ms through .NET; **SLH-DSA-SHA2-128s** (FIPS 205 Table 2: public key 32 B, secret key 64 B, signature 7,856 B)
  signs in 822 ms and verifies in 0.78 ms through OpenSSL, and in 1,239 ms and 1.26 ms through Puck's C# (keygen 108 ms
  and 163 ms). Puck's C# is about 1.5 times OpenSSL's time.
- **Against the 2 s edit-to-pixels budget:** an edit signs one manifest with ML-DSA-87, under 0.1 % of it. The root
  signs only certificates, off the edit path; its 1.24 s would be 62 % of the budget if it were on it.
- **The others, for the choice:** SLH-DSA (OpenSSL) signs in 40 ms (SHA2-128f), 65 ms (SHA2-192f) and 1.29 s (SHA2-256s)
  and verifies in 2.4, 3.4 and 1.7 ms. Only the SHA2-128 sets hash with SHA-256 alone (FIPS 205 §11.2.1); 192 and 256
  also use SHA-512.
- **Measured:** SHA-256 of 4 KiB takes 10.3 µs (398 MB/s), as wave 0's 406 MB/s found.
- **Inferred, not measured:** .NET on Linux uses OpenSSL, so `SlhDsa` should be supported there with OpenSSL 3.5 or later.

The first run also timed Puck's former C# Ed25519 for scale (sign 8.7 ms, verify 9.2 ms); it was removed with Ed25519.
