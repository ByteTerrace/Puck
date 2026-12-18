# P3 probe: post-quantum and composite signatures on the 2060

Measured 2026-12-18 on the i5-8400 (6 cores, no SHA extensions), Windows 11 10.0.26300, .NET 11.0.1 Release:
`dotnet run -c Release` (Program.cs: .NET's providers, Puck's SLH-DSA-SHA2-256s and both composites in `bootstrap/Crypto`)
and `node sign.mjs` (OpenSSL 3.5.9 through node v26.14.0, which has SLH-DSA where .NET on Windows does not). Median and
max of 20 after 3 warm-ups, over a 4 KiB message (a manifest).

```
Microsoft Windows 10.0.26300; X64; .NET 11.0.1; 6 cpus; no debugger; optimized build True
MLDsa.IsSupported True, SlhDsa.IsSupported False (SlhDsa is [Experimental] SYSLIB5006 in .NET 11; MLDsa is not)
SHA-256 of 4 KiB: 10.2 us median, 12.7 us max per hash (20 samples of 1000 hashes; 401.2 MB/s)
ML-DSA-65: pk 1952 B, sk 4032 B (seed 32 B), sig 3309 B; keygen 1.001 ms median, 2.231 ms max; sign 0.603 ms median, 1.846 ms max; verify 0.096 ms median, 0.099 ms max
ML-DSA-87: pk 2592 B, sk 4896 B (seed 32 B), sig 4627 B; keygen 1.365 ms median, 3.394 ms max; sign 0.489 ms median, 3.298 ms max; verify 0.131 ms median, 0.169 ms max
SLH-DSA-SHA2-128s: not supported by .NET here (no Windows provider); pk 32 B, sk 64 B, sig 7856 B
SLH-DSA-SHA2-128f: not supported by .NET here (no Windows provider); pk 32 B, sk 64 B, sig 17088 B
SLH-DSA-SHA2-192f: not supported by .NET here (no Windows provider); pk 48 B, sk 96 B, sig 35664 B
SLH-DSA-SHA2-256s: not supported by .NET here (no Windows provider); pk 64 B, sk 128 B, sig 29792 B
SLH-DSA-SHA2-256s (Puck's C#, bootstrap/Crypto, hedged): pk 64 B, sk 128 B, sig 29792 B; keygen 155.1 ms median, 157.6 ms max; sign 1947.3 ms median, 1962.7 ms max; verify 2.680 ms median, 2.770 ms max
root composite slhdsa256s-ecdsa-p384-sha512 (Puck: SLH-DSA C# + .NET ECDsa): pk 161 B, sk 192 B, sig 29895 B; sign 1947.4 ms median, 1955.1 ms max; verify 3.359 ms median, 3.452 ms max
signer composite mldsa87-ecdsa-p384-sha512 (.NET CompositeMLDsa): pk 2689 B, sk 96 B, sig 4731 B; keygen 2.610 ms median, 2.684 ms max; sign 1.703 ms median, 4.048 ms max; verify 0.678 ms median, 0.698 ms max
===
node v26.14.0, OpenSSL 3.5.9, win32 x64
SHA-256 of 4 KiB: 9.890 us median, 10.8 us max per hash (20 samples of 1000 hashes, node call overhead included)
ecdsa-p384-sha384: sig 103 B (DER); sign 0.851 ms median, 0.905 ms max; verify 0.692 ms median, 0.723 ms max
ml-dsa-65: sig 3309 B, spki 1974 B; keygen 0.230 ms median, 0.265 ms max; sign 1.554 ms median, 3.043 ms max; verify 0.216 ms median, 0.218 ms max
ml-dsa-87: sig 4627 B, spki 2614 B; keygen 0.320 ms median, 0.386 ms max; sign 1.045 ms median, 2.037 ms max; verify 0.330 ms median, 0.336 ms max
slh-dsa-sha2-128s: sig 7856 B, spki 50 B; keygen 108.4 ms median, 108.8 ms max; sign 823.7 ms median, 835.9 ms max; verify 0.828 ms median, 0.902 ms max
slh-dsa-sha2-128f: sig 17088 B, spki 50 B; keygen 1.695 ms median, 1.900 ms max; sign 39.7 ms median, 40.1 ms max; verify 2.343 ms median, 2.401 ms max
slh-dsa-sha2-192f: sig 35664 B, spki 66 B; keygen 2.488 ms median, 2.543 ms max; sign 65.3 ms median, 67.1 ms max; verify 3.502 ms median, 3.562 ms max
slh-dsa-sha2-256s: sig 29792 B, spki 82 B; keygen 103.5 ms median, 104.3 ms max; sign 1291.1 ms median, 1306.2 ms max; verify 1.768 ms median, 1.831 ms max
```

## What it shows

- **The chosen pair** (choice 14, revised): composites at NIST category 5, each valid only if both halves verify.
  - **Signers and nodes:** `mldsa87-ecdsa-p384-sha512`, draft-ietf-lamps-pq-composite-sigs-15's id-MLDSA87-ECDSA-P384-SHA512
    through .NET's `CompositeMLDsa` (`[Experimental]` SYSLIB5006 in .NET 11, supported here). Public key 2,689 B, secret
    96 B, signature 4,627 B plus 102 to 104 B of DER ECDSA (4,731 B here). Signs in 1.70 ms and verifies in 0.68 ms.
  - **The owner's root:** `slhdsa256s-ecdsa-p384-sha512`, SLH-DSA-SHA2-256s (FIPS 205 Table 2: public key 64 B, secret
    key 128 B, signature 29,792 B) with ECDSA P-384 in draft-15's construction. Public key 161 B, secret 192 B, signature
    29,895 B here. Signs in 1.95 s and verifies in 3.4 ms. Its SLH-DSA half is Puck's C# (keygen 155 ms, sign 1,947 ms,
    verify 2.68 ms), about 1.5 times OpenSSL's (103.5 ms, 1,291 ms, 1.77 ms).
- **Against the 2 s edit-to-pixels budget:** an edit signs one manifest with the signer composite, under 0.1 % of it.
  The root signs only certificates and the owner's leases, off the edit path.
- **Measured:** .NET 11 on Windows supports ML-DSA and the ML-DSA composites (Windows CNG), not SLH-DSA:
  `SlhDsa.IsSupported` is false, and `SlhDsa` is still `[Experimental]`.
- **The others, for the record:** SLH-DSA (OpenSSL) SHA2-128s signs in 824 ms, 128f in 40 ms, 192f in 65 ms; only the
  SHA2-128 sets hash with SHA-256 alone (FIPS 205 §11.2.1), so 256s adds SHA-512 (§11.2.2).
- **Measured:** SHA-256 of 4 KiB takes 10.2 µs (401 MB/s), as wave 0's 406 MB/s found.
- **Inferred, not measured:** .NET on Linux uses OpenSSL, so `SlhDsa` and `CompositeMLDsa` depend on its version there.

Earlier runs timed SLH-DSA-SHA2-128s (Puck's C#: keygen 163 ms, sign 1,239 ms, verify 1.26 ms) and Puck's former C#
Ed25519 (sign 8.7 ms, verify 9.2 ms); both were removed.
